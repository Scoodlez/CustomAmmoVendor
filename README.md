# CustomAmmoVendor

A SPT 4.0 server mod that creates a custom ammo round by cloning an existing vanilla ammo template and adds it to a trader's inventory at a configurable loyalty level.

## Features

- Clone any vanilla ammo type as the base for a new round
- Override any stat: Damage, Penetration, Armor Damage, Velocity, Fragmentation, Ricochet
- Add to any trader at any loyalty level (1–4)
- Set price in roubles, stack size, and optional buy limit per refresh
- All settings live in `db/custom_ammo_config.json` — no recompile needed

## Installation

1. Place the `CustomAmmoVendor` folder into:
   ```
   [SPT install]\SPT\user\mods\CustomAmmoVendor\
   ```
2. Start SPT. Done.

## Configuration

Edit `db/custom_ammo_config.json`:

```jsonc
{
  // Template ID of the vanilla ammo to clone as a base.
  // Find IDs at: https://db.sp-tarkov.com/search/
  "BaseAmmoTemplateId": "56d59d3ad2720bdb418b4577",  // 9x19 LUGER CCI

  // Trader to sell the ammo. Common trader IDs:
  //   Prapor    = 54cb50c76803fa8b248b4571
  //   Therapist = 54cb57776803fa99248b456e
  //   Skier     = 58330581ace78e27b8b10cee
  //   Peacekeeper = 5935c25fb3acc3127c3d8cd9
  //   Mechanic  = 5a7c2eca46aef81a7ca2145d
  //   Ragman    = 5ac3b934156ae10c4430e83c
  //   Jaeger    = 5c0647fdd443bc2504c2d371
  "TraderId": "54cb50c76803fa8b248b4571",

  "LoyaltyLevel": 1,       // 1–4
  "StackSize": 120,         // rounds per listing
  "BuyRestrictionMax": 0,  // 0 = unlimited per refresh
  "PriceRoubles": 800,

  "Stats": {
    "Name": "Custom 9x19 AP",
    "ShortName": "9AP",
    "Description": "Experimental armor-piercing 9x19mm round.",
    "Damage": 52,
    "PenetrationPower": 38,
    "ArmorDamage": 34.0,
    "InitialSpeed": 415.0,
    "BallisticCoeficient": 0.143,
    "FragmentationChance": 0,
    "RicochetChance": 0,
    "StackMaxSize": 200
  }
}
```

## Mod Folder Structure

```
SPT\user\mods\CustomAmmoVendor\
├── CustomAmmoVendor.dll
├── package.json
├── README.md
└── db\
    └── custom_ammo_config.json
```

## Building from Source

Requires .NET 9 SDK and Visual Studio 2022 (or `dotnet` CLI).

```
dotnet build CustomAmmoVendor.csproj -c Release
```

Copy the output DLL into your mod folder alongside `package.json` and `db/`.

## Notes

- The custom ammo gets a stable internal ID (`CustomAmmoVendor_ammo_001`) so it persists across restarts.
- Locale strings (Name, ShortName, Description) are injected into all game languages, so the item name displays correctly regardless of client language setting.
- Only one custom ammo per install of this mod. If you want multiple custom rounds, run multiple instances of the mod with different folder names — but you'll need to change `CustomAmmoItemId` in the source to avoid collisions.

## Compatibility

SPT 4.0.x
