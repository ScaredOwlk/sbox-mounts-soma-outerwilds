# Outer Wilds mount for s&box

Loads assets from an installed copy of **Outer Wilds** (Steam app 753640) directly into s&box. This mount
does not ship or copy the game's files.

## Installation

1. Install or verify **Outer Wilds** in Steam.
2. Put the `outerwilds/` folder next to the other mount folders in `sbox-mounts`.
3. Start s&box or reload mounts from the mount manager.

The mount looks for the game at `<Steam library>/steamapps/common/Outer Wilds/OuterWilds_Data`.
If the game is installed through another Steam library, Steam's library and app APIs select the data folder
automatically.

## Included resources

| Outer Wilds source | s&box resource |
|---|---|
| Unity models and meshes | Models under `models/` and `characters/` |
| Textures and materials | Resources under `textures/` and `materials/` |
| Unity scenes | Maps under `maps/` |
| Animations and character rigs | Character models and NPC prefabs |
| Ship parts, lamps, lights and thruster flames | `entities/items/ship`, `entities/ship/` |
| Dream candles and grapple totems | Item prefabs under `entities/items/` |
| Ghostbird and prisoner prefabs | NPC prefabs under `entities/npcs/` |
| The ghostbird artifact | `entities/weapons/artifact` |
| Outer Wilds sounds | Resources under `sounds/` |

The mount streams meshes, textures and audio from the game's Unity asset bundles. It ignores the
`invisibleplanet/` streaming bundles, so large Ash Twin Project memories are not loaded.

### NPCs

Ghostbird and Prisoner models are registered as NPC prefabs. They include a capsule collider, rigid body,
NavMesh agent, navigation and senses components, and a ghostbird behavior component. NPC behavior can patrol,
investigate, chase and attack; the artifact found in the ghostbird prefab is also available as a separate weapon.

### Items

The mount registers the following items:

- Dream Candles
- Small Dream Candles
- Single Dream Candles
- Grapple Totems
- The ship

These prefabs reuse the game's model hierarchy, glow materials and, where available, matching sounds.

### Ship

The ship mount reads the `Ship_Body` prefab and builds:

- A complete ship body model
- An animated/opening hatch model
- Thruster flame models and materials
- Ship lights
- The pilot seat location
- The ship item prefab

Ship cues are matched against the game's sound names where a matching clip exists.

### Artifact

The artifact prefab is reconstructed from the lantern hierarchy in the ghostbird model. It supports conceal,
unconceal, focus, unfocus and looping/firing sounds, and exposes the focused light through `IArtifactLight`
for items that want to react to it.

## Conversion notes

- Unity Y-up coordinates are converted to s&box Z-up units.
- Textures are loaded from the game's asset bundles.
- Normal and roughness maps, metallic channels and AO channels are repacked where the source format allows it.
- Character skins and animations are streamed from the relevant mesh bundles.
- Scene stand-ins are replaced with real streamed assets where a matching texture or mesh is found.
- Duplicate resource names are disambiguated with their Unity asset IDs.
- Missing and unsupported bundles are skipped and reported in the s&box console.

## Limitations

- The mount is intended for assets that exist in the installed game; it cannot add missing DLC or Steam depot files.
- Streaming bundles can vary with game version and depot.
- Bundle-specific mesh, material or animation parsing may leave console warnings for unsupported assets.
- The ship, item and ghostbird implementations cover the prefabs currently discovered by the mount; prefabs that
  are not present in the loaded level or asset files will not be registered.

## Development

The mount source is in `Code/` and uses the s&box mount APIs from the `.sbproj` package.

```text
outerwilds/
  .sbproj
  Code/
    Base/
    Games/OuterWilds/
  README.md
```

The main mount entry point is `Code/Games/OuterWilds/Mount.cs`. Shared Unity asset loading lives in
`Code/Base/`, with Outer Wilds-specific ship, entity and ghostbird code in `Code/Games/OuterWilds/`.
