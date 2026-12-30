heya i told claude to "make my fayvrite gaems work s&box no mistake" and voila
made for fun don't expect quality, i don't know any coding whatsoever lol

just download the code and put it in your s&box folder under mounts



tried to get things accurate but it falls behind in some places


made on claude free tier lol



# Outer Wilds

Content

Artifact "weapon"
Dream Candles
Grapple totem
Hearthian Ships
Stranger Ship

Inhabitant of the Stranger characters, full list with replicated behaviour
Prisoner friendly

Map loading is in better shape, not good stilll, no idea what to do with the whole gravity thing, also no colliders

Problems

maps load but not well at all, maybe i'll fix idk
don't load solarsystem. do not. or do if you have like a nasa supercomputer or something

Dream World items need to be fixed, Simulation effects showing up

# SOMA

All hostile NPCS replicated with game accurate behaviour
K8 friend
Stungun and Omnitool weapons !!!BROKEN!!!
Decent Map loading


Problems

maps have no skyboxes, lighting is kinda okayish
some things are the wrong scale, some things have no collision, doors do not work

# Overlord and Overlord II

NPCs and Maps

Overlord - Roams, commands minions and attacks
Minions - Brown, Red, Green, Blue, all have most behaviours, Reds shoot fireballs, Blues revive and heal, Greens latch onto foes

Enemies too


Problems
Map loading is okay 

# everything below is sloppy slop slop

A collection of experimental s&box mounts that load assets, models and entities from installed games.
The mounts read supported game files at runtime and do not include game assets or replace the source games.

## Mounts

| Mount | Source game | Steam app | Documentation |
|---|---|---:|---|
| SOMA | SOMA | 282140 | [`Soma/README.md`](Soma/README.md) |
| Outer Wilds | Outer Wilds | 753640 | [`outerwilds/README.md`](outerwilds/README.md) |

Each mount is a separate s&box package. Mount-specific setup, resource names and implementation status are
documented in that mount's README.

## Installation

1. Install the source game from Steam.
2. Put this repository or the individual mount folder next to the other mount folders in the s&box mount workspace.
3. Open or reload s&box mounts and select the mount.

The mount must be able to discover the game through Steam. It does not extract or copy assets from the installed
game into the repository.

## Repository layout

```text
Soma/
  .sbproj                 SOMA mount package
  Code/                   Mount implementation
  Mounts/soma/            Local mount output
  README.md

outerwilds/
  .sbproj                 Outer Wilds mount package
  Code/
    Base/                 Shared Unity asset-loading code
    Games/OuterWilds/     Outer Wilds-specific loaders and prefabs
  README.md
```

## Development

Both mounts use s&box mount APIs and C# projects configured for the s&box managed assemblies. Open a mount folder
as a package in s&box, or build it through the s&box project workflow.

Game-specific code should remain under the corresponding mount's `Code/Games/` directory. Shared Unity loading
code belongs under `outerwilds/Code/Base/` until it is extracted into a separate shared package.

## Status

These are community, work-in-progress mounts. Parser and in-game behavior may differ by game version, Steam depot
and s&box API version. Unsupported assets are skipped or omitted, and implementation gaps are called out in the
mount-specific READMEs.

## Source games

SOMA and Outer Wilds are developed and published by their respective owners. This project is an independent asset
mount for s&box and is not affiliated with or endorsed by Frictional Games or Mobius Digital.
