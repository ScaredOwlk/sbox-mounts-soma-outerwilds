# Overlord mounts for s&box

Loads assets from **Overlord** and **Overlord II** directly into s&box. This mount does not ship or copy the
games' files.

## Mounts

| Mount | Source game | Steam app |
|---|---|---:|
| `overlord` | Overlord | 11450 |
| `overlord2` | Overlord II | 12810 |

The original Overlord mount also checks Steam app 12710 for additional installed game files.

## Installation

1. Install or verify the source game in Steam.
2. Put the `Overlord/` folder next to the other mount folders in `sbox-mounts`.
3. Start s&box or reload mounts from the mount manager.
4. Select `overlord` or `overlord2`.

## Included resources

- Models, textures and materials from PRP, PSP, PVP and RPK resource packs
- Maps from OMP files
- Brown, red, green and blue minions
- Overlord and enemy or friendly creature prefabs
- Netherworld gates
- An Overlord gate
- Deep water
- The gauntlet

The gauntlet charges the player's minions toward the aimed point. Its secondary action recalls nearby minions
that are charging.

## Maps

OMP maps are converted into s&box scenes with generated terrain, placed models and creature spawns. A default
directional light and a spawn point are also created.

## Conversion notes

- RPK packs are indexed for models, meshes, animations, materials and textures.
- Texture colour, normal and alpha-mask data is converted to s&box textures and materials.
- Source Y-up coordinates are converted to s&box coordinates.
- Duplicate resource names are disambiguated with unique mounted paths.
- Unsupported or malformed packs are skipped and reported in the s&box console.

## Limitations

- The mount needs an installed game and cannot add missing DLC or Steam depot files.
- Support varies by resource-pack and map format version.
- Map logic, triggers, scripted events and some level objects may not be reproduced.
- Creature recognition is based on model and template names. Unknown creatures may use generic roles or
  fallback placeholder models.
- Generated gates and items use simple s&box geometry rather than complete original models.
- Terrain, collision and navigation may differ from the source games.
- Unsupported RPK, PSP, PVP or PRP files may be skipped with warnings.

## Development

The mount source is in `Code/` and uses the s&box mount APIs from `overlord.sbproj`.

```text
Overlord/
  overlord.sbproj
  Code/
    Assembly.cs
    GameMount.cs
    Formats/
    Gameplay/
    Resources/
  README.md
  THIRD_PARTY.md
```

The main mount entry points are `OverlordGame` and `Overlord2Game` in `Code/GameMount.cs`. Format readers are in
`Code/Formats/`, resource conversion and map loading in `Code/Resources/`, and gameplay components in
`Code/Gameplay/`.
