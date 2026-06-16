using System;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Logging;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using SysIO = System.IO;

namespace CustomAmmoVendor
{
    // ──────────────────────────────────────────────
    // Mod Metadata
    // ──────────────────────────────────────────────

    public record ModMetadata : AbstractModMetadata
    {
        public override string ModGuid { get; init; } = "com.scoodlez.customammovendor";
        public override string Name { get; init; } = "CustomAmmoVendor";
        public override string Author { get; init; } = "Scoodlez";
        public override List<string>? Contributors { get; init; } = null;
        public override SemanticVersioning.Version Version { get; init; } = new("1.0.0");
        public override SemanticVersioning.Range SptVersion { get; init; } = new("~4.0.0");
        public override string License { get; init; } = "MIT";
        public override List<string>? Incompatibilities { get; init; } = null;
        public override Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; } = null;
        public override string? Url { get; init; } = null;
        public override bool? IsBundleMod { get; init; } = false;
    }

    // ──────────────────────────────────────────────
    // Config Models
    // ──────────────────────────────────────────────

    /// <summary>
    /// Root config — contains a list of rounds to register and sell.
    /// </summary>
    public class CustomAmmoConfig
    {
        public List<AmmoRound> Rounds { get; set; } = [];
    }

    public class AmmoRound
    {
        /// <summary>Unique 24-character hex ID for this custom round. Must not clash with any other item.</summary>
        public string ItemId { get; set; } = "";

        /// <summary>Template ID of the vanilla ammo to clone as a base. Find IDs at: https://db.sp-tarkov.com/search/</summary>
        public string BaseAmmoTemplateId { get; set; } = "";

        /// <summary>
        /// Trader to sell the ammo. Common IDs:
        ///   Prapor      = 54cb50c76803fa8b248b4571
        ///   Therapist   = 54cb57776803fa99248b456e
        ///   Skier       = 58330581ace78e27b8b10cee
        ///   Peacekeeper = 5935c25fb3acc3127c3d8cd9
        ///   Mechanic    = 5a7c2eca46aef81a7ca2145d
        ///   Ragman      = 5ac3b934156ae10c4430e83c
        ///   Jaeger      = 5c0647fdd443bc2504c2d371
        /// </summary>
        public string TraderId { get; set; } = "54cb50c76803fa8b248b4571";

        /// <summary>Loyalty level required to buy (1-4).</summary>
        public int LoyaltyLevel { get; set; } = 1;

        /// <summary>How many rounds are listed in the trader stack.</summary>
        public int StackSize { get; set; } = 120;

        /// <summary>Max purchases per trader refresh. 0 = unlimited.</summary>
        public int BuyRestrictionMax { get; set; } = 0;

        /// <summary>Price in roubles.</summary>
        public int PriceRoubles { get; set; } = 800;

        /// <summary>Stats to apply to the cloned ammo.</summary>
        public CustomAmmoStats Stats { get; set; } = new();
    }

    public class CustomAmmoStats
    {
        public string Name { get; set; } = "";
        public string ShortName { get; set; } = "";
        public string Description { get; set; } = "";
        public int Damage { get; set; }
        public int PenetrationPower { get; set; }
        public float ArmorDamage { get; set; }
        public float InitialSpeed { get; set; }
        public float BallisticCoeficient { get; set; }
        public int FragmentationChance { get; set; }
        public int RicochetChance { get; set; }
        public int StackMaxSize { get; set; }
    }

    // ──────────────────────────────────────────────
    // Fluent Assort Builder (ported from SPT examples)
    // ──────────────────────────────────────────────

    [Injectable(TypePriority = OnLoadOrder.PostDBModLoader + 1)]
    public class FluentTraderAssortCreator(
        DatabaseService databaseService,
        ISptLogger<FluentTraderAssortCreator> logger)
    {
        private readonly List<Item> _itemsToSell = [];
        private readonly Dictionary<MongoId, List<List<BarterScheme>>> _barterScheme = new();
        private readonly Dictionary<MongoId, int> _loyaltyLevel = new();

        public FluentTraderAssortCreator CreateSingleAssortItem(MongoId itemTpl, MongoId? itemId = null)
        {
            var newItem = new Item
            {
                Id = itemId ?? new MongoId(),
                Template = itemTpl,
                ParentId = "hideout",
                SlotId = "hideout",
                Upd = new Upd
                {
                    UnlimitedCount = false,
                    StackObjectsCount = 100
                }
            };
            _itemsToSell.Add(newItem);
            return this;
        }

        public FluentTraderAssortCreator AddStackCount(int stackCount)
        {
            _itemsToSell[0].Upd!.StackObjectsCount = stackCount;
            return this;
        }

        public FluentTraderAssortCreator AddBuyRestriction(int maxBuyLimit)
        {
            _itemsToSell[0].Upd!.BuyRestrictionMax = maxBuyLimit;
            _itemsToSell[0].Upd!.BuyRestrictionCurrent = 0;
            return this;
        }

        public FluentTraderAssortCreator AddLoyaltyLevel(int level)
        {
            _loyaltyLevel[_itemsToSell[0].Id] = level;
            return this;
        }

        public FluentTraderAssortCreator AddMoneyCost(MongoId currencyType, int amount)
        {
            var barter = new BarterScheme { Count = (double)amount, Template = currencyType };
            var rootId = _itemsToSell[0].Id;
            if (!_barterScheme.TryAdd(rootId, [[barter]]))
                logger.Warning($"[CustomAmmoVendor] Unable to add barter scheme for currency: {currencyType}");
            return this;
        }

        public FluentTraderAssortCreator? Export(string traderId)
        {
            var traderData = databaseService.GetTables().Traders?.GetValueOrDefault(traderId);
            if (traderData is null)
            {
                logger.Error($"[CustomAmmoVendor] Trader '{traderId}' not found — cannot export assort.");
                Reset();
                return null;
            }

            if (_itemsToSell.Count == 0)
            {
                logger.Error("[CustomAmmoVendor] No items staged — Export() called without CreateSingleAssortItem().");
                Reset();
                return null;
            }

            var rootId = _itemsToSell[0].Id;

            if (traderData.Assort.Items.Exists(x => x.Id == rootId))
            {
                logger.Error($"[CustomAmmoVendor] Item key {rootId} already in trader assort — skipping duplicate.");
                Reset();
                return null;
            }

            traderData.Assort.Items.AddRange(_itemsToSell);
            traderData.Assort.BarterScheme[rootId] = _barterScheme[rootId];
            traderData.Assort.LoyalLevelItems[rootId] = _loyaltyLevel[rootId];

            Reset();
            return this;
        }

        private void Reset()
        {
            _itemsToSell.Clear();
            _barterScheme.Clear();
            _loyaltyLevel.Clear();
        }
    }

    // ──────────────────────────────────────────────
    // Main Mod Class
    // ──────────────────────────────────────────────

    [Injectable(TypePriority = OnLoadOrder.PostDBModLoader + 2)]
    public class CustomAmmoVendorMod(
        ISptLogger<CustomAmmoVendorMod> logger,
        DatabaseService databaseService,
        FluentTraderAssortCreator fluentAssortCreator,
        ICloner cloner
    ) : IOnLoad
    {
        private const string ConfigFileName = "custom_ammo_config.json";

        public Task OnLoad()
        {
            var modDir = SysIO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                         ?? AppContext.BaseDirectory;
            var configPath = SysIO.Path.Combine(modDir, "db", ConfigFileName);

            if (!SysIO.File.Exists(configPath))
            {
                logger.Warning($"[CustomAmmoVendor] Config not found at: {configPath}. No changes applied.");
                return Task.CompletedTask;
            }

            CustomAmmoConfig? config;
            try
            {
                var json = SysIO.File.ReadAllText(configPath);
                config = JsonSerializer.Deserialize<CustomAmmoConfig>(
                    json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                );
            }
            catch (Exception ex)
            {
                logger.Error($"[CustomAmmoVendor] Failed to parse config: {ex.Message}");
                return Task.CompletedTask;
            }

            if (config is null || config.Rounds.Count == 0)
            {
                logger.Warning("[CustomAmmoVendor] Config is empty or has no rounds. No changes applied.");
                return Task.CompletedTask;
            }

            var tables = databaseService.GetTables();
            var items = tables.Templates?.Items;
            var locales = databaseService.GetLocales();

            if (items is null)
            {
                logger.Error("[CustomAmmoVendor] Item database is null — aborting.");
                return Task.CompletedTask;
            }

            int registered = 0;

            foreach (var round in config.Rounds)
            {
                if (string.IsNullOrEmpty(round.ItemId) || string.IsNullOrEmpty(round.BaseAmmoTemplateId))
                {
                    logger.Warning($"[CustomAmmoVendor] Skipping round with missing ItemId or BaseAmmoTemplateId.");
                    continue;
                }

                // ── Clone base template ──
                if (!items.TryGetValue(round.BaseAmmoTemplateId, out var baseTemplate))
                {
                    logger.Error($"[CustomAmmoVendor] Base template '{round.BaseAmmoTemplateId}' not found — skipping '{round.Stats.Name}'.");
                    continue;
                }

                var customAmmo = cloner.Clone(baseTemplate);
                if (customAmmo?.Properties is null)
                {
                    logger.Error($"[CustomAmmoVendor] Failed to clone '{round.BaseAmmoTemplateId}' — skipping '{round.Stats.Name}'.");
                    continue;
                }

                customAmmo.Id = round.ItemId;
                var stats = round.Stats;

                // ── Apply stat overrides ──
                customAmmo.Properties.Damage              = stats.Damage;
                customAmmo.Properties.PenetrationPower    = stats.PenetrationPower;
                customAmmo.Properties.ArmorDamage         = stats.ArmorDamage;
                customAmmo.Properties.InitialSpeed        = stats.InitialSpeed;
                customAmmo.Properties.BallisticCoeficient = stats.BallisticCoeficient;
                customAmmo.Properties.FragmentationChance = stats.FragmentationChance;
                customAmmo.Properties.RicochetChance      = stats.RicochetChance;
                customAmmo.Properties.StackMaxSize        = stats.StackMaxSize;

                // ── Register in item database ──
                items[round.ItemId] = customAmmo;

                // ── Add our new ammo ID to every magazine/chamber filter that already
                //    accepts the base ammo. Tarkov magazines AND weapon chambers whitelist
                //    exact item IDs in Properties.Filters[].Filter — caliber match alone is
                //    not enough for a round to be loadable. Cartridges = magazine well slots,
                //    Chambers = direct weapon chamber slots (bolt-actions, break-actions, and
                //    the chamber round on many semi-autos). Both must be patched or the round
                //    will show up in the trader but refuse to load/fire. ──
                int patchedSlots = 0;
                foreach (var item in items.Values)
                {
                    if (item.Properties is null)
                        continue;

                    var slotGroups = new[] { item.Properties.Cartridges, item.Properties.Chambers };

                    foreach (var slotGroup in slotGroups)
                    {
                        if (slotGroup is null) continue;

                        foreach (var slot in slotGroup)
                        {
                            var filters = slot.Properties?.Filters;
                            if (filters is null) continue;

                            foreach (var filter in filters)
                            {
                                if (filter.Filter is null) continue;
                                if (filter.Filter.Contains(round.BaseAmmoTemplateId))
                                {
                                    filter.Filter.Add(round.ItemId);
                                    patchedSlots++;
                                }
                            }
                        }
                    }
                }
                logger.Info($"[CustomAmmoVendor] '{stats.Name}' added to {patchedSlots} magazine/chamber filter(s).");

                // ── Inject locale strings ──
                if (locales?.Global is not null)
                {
                    foreach (var (_, lazyLocale) in locales.Global)
                    {
                        var itemId = round.ItemId;
                        lazyLocale.AddTransformer(dict =>
                        {
                            dict!.TryAdd($"{itemId} Name",        stats.Name);
                            dict!.TryAdd($"{itemId} ShortName",   stats.ShortName);
                            dict!.TryAdd($"{itemId} Description", stats.Description);
                            return dict;
                        });
                    }
                }

                // ── Add to trader assort ──
                var builder = fluentAssortCreator
                    .CreateSingleAssortItem(round.ItemId)
                    .AddStackCount(round.StackSize)
                    .AddMoneyCost(Money.ROUBLES, round.PriceRoubles)
                    .AddLoyaltyLevel(round.LoyaltyLevel);

                if (round.BuyRestrictionMax > 0)
                    builder = builder?.AddBuyRestriction(round.BuyRestrictionMax);

                var result = builder?.Export(round.TraderId);

                if (result is not null)
                {
                    logger.Success($"[CustomAmmoVendor] '{stats.Name}' → trader '{round.TraderId}' | LL{round.LoyaltyLevel} | {round.PriceRoubles}₽ | x{round.StackSize}");
                    registered++;
                }
                else
                {
                    logger.Error($"[CustomAmmoVendor] Failed to add '{stats.Name}' to trader assort.");
                }
            }

            logger.Success($"[CustomAmmoVendor] Done — {registered}/{config.Rounds.Count} rounds registered.");
            return Task.CompletedTask;
        }
    }
}
