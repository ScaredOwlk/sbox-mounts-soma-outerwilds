# SOMA mount for s&box

Loads props, NPCs and maps from an installed copy of SOMA (Steam app 282140).
Drop this `Soma/` folder next to the other mounts in `Facepunch/sbox-mounts` (same layout as `Overgrowth/`).

| SOMA source | s&box resource |
|---|---|
| `entities/**/*.ent` | Model (`mount://soma/<path>.vmdl`) |
| `.ent` that looks like a character (agent/npc/creature type, or a walk/run clip) | NPC prefab (`<path>.prefab`, tag `npc`) |
| `static_objects/**/*.dae` | Model |

Conversion: Collada `.dae` meshes, skins and `.dae_anim` clips (resampled at 30 fps), HPL3 `.mat` -> `shaders/complex.shader`
(Diffuse + NMap), DDS via `TextureLoader.FromDds`, convex-hull physics for props, Y-up metres -> Z-up inches.
NPCs wander the NavMesh and play idle/walk/run sequences by speed (`UseAnimGraph = false`).

## Untested (not compiled here, no .NET SDK)
- Winding: if faces are inside out set `SomaModelConverter.FlipWinding = true`.
- Facing: if characters face sideways, change the `Y_UP` matrix in `Basis`.
- Guessed: `ModelBuilder.AddBody(...).AddHull(...)`, `AddFrame(Transform[])`, `ComputeTangents` quality, `.ent` element names (parsed leniently; check a real file).

## Not handled
FBX-only meshes/clips, animation events, exact physics shapes.


## Scripting API (port of `script/helpers/helper_ai.hps`)

`Code/Script/SomaScript.cs` is a static class with every function from `helper_ai.hps`, same names and argument
order (`SomaScript.Agent_FaceEntity(...)`, `SomaScript.Pathfinder_Track_Add(...)`, `SomaScript.NPC_PlayEmotion(...)`...).
Entity names support `*` and `?` wildcards. AngelScript callback *names* became delegates, e.g.
`Pathfinder_MoveTo("guard", pos, (name, reached) => ...)`.

Every SOMA NPC prefab now carries: `SomaAgent`, `SomaCharMover`, `SomaPathfinder`, `SomaBarkMachine`,
`SomaHeadTracker`, `SomaNpc` and `SomaNpcAnimator`. `SomaCritter` is separate (add it to any object for `Critter_*`).

Not real yet:
emotions (stored only, no face morphs), transition animations, `Pathfinder` result callbacks (always report success),
`CharMover_SetWallAvoidanceActive` (stored only). Map entities (path nodes, groups) can't exist until maps load,
so node/entity lookups match any scene object by name.


## Agents (from `script/agents`) and entity variables

Agent setup now follows the real `.ent` data and `Agent_Humanoid(_NPC).hps` / `Agent_SwimBot.hps`:

- **Body:** `CharBodySize` (metres, width/height/depth) sizes the collider.
- **Animations:** `CharMover_IdleAnim/WalkAnim/RunAnim/BackwardAnim` choose the clips. `CharMover_IdleExtraAnim` is a name prefix
  (`idle_extra0` matches `idle_extra01..03`) played at random every `IdleExtraMinWait`-`IdleExtraMaxWait` seconds while idle.
  A negative animation `Speed` (e.g. `walk_backwards` = walk.dae_anim at -2.7) plays the clip reversed.
- **Locomotion thresholds** are the ones the humanoid script sets (stopped to walk 0.05 m/s, walk to stopped 0.025, walk to run 3, run to walk 0.8).
  `Movement_ForwadSpeed` (sic) is metres per second, default 1. Speed state 1 (run) is three times that.
- **Head tracker:** `HeadTracker_Bones/BoneMuls/SpeedMul/MaxSpeed/MaxAngle` now rotate the real neck/head bones (after animation).
  The target is the player camera unless `HeadTracker_SetTargetEntity` is used. It pauses during idle extras.
- **Humanoid NPC behaviour:** main animation turns movement animations off; `NPC_MoveToNode` turns them on and the main animation
  resumes on arrival; extra animations return to main; `Interact()` stops the pathfinder.
- **SwimBot** (`EntityType` containing `SwimBot`): no NavMesh. `SomaCharMover` moves it in 3D (acceleration, wall avoidance traces,
  pitch 0.3, banking 0.3/45 degrees), `SomaSwimBot` ports the bubble speed states, loop-sound state and force emitter.
  Bubbles and loop sounds are raised as events only (no particles; loop sounds are played by `SomaVoice`).
- **Attacker callbacks:** `Attacker_GetTeleportPos/GetDamageCallback/GetCustomCallback` read the strings stored on `SomaAgent`.

Entities with `Prop_Rigid` type are never turned into NPCs, even with animations.

Still missing: FBX meshes and animations (e.g. `construct_upsilon_infected` uses `.fbx`, so it's skipped), animation events
(parsed into `SomaAnimationRef.Events`, not played), sounds, `.ent` lights/billboards, state machine and the pathfinder's node graph (maps).


## Fixes from the first in-game test

- **Spaghetti characters:** `Model.Builder.AddBone` wants the bind pose in model space; the converter was passing parent-local
  transforms. Animation frames stay parent-local. dae_anim clips also keep their place on a shared timeline (idle is 5.0-10.0 s,
  walk 4.33-8.03 s), so baking now starts at the clip's first key.
- **Animation Speed** is applied at playback (`Renderer.PlaybackRate`), not when baking. Walk/run use Speed times the real move
  speed in m/s (HPL3 `SetMoveSpeedAnimMul`), clamped to 0.3-4. Negative Speed still bakes the clip reversed.
- **Moving and noticing:** prefabs now carry `NavigationLayer`, `SensesLayer` and `SpeechLayer` (BaseNpc schedules need them), and the
  root is `NetworkMode.Object` with the `removable` tag. NPCs need a NavMesh in the scene to wander.
- **Player reaction:** when `SomaAgent` sees (140 degrees, 1200 in) or hears (250 in) the player, the NPC turns, plays its
  `hear_player`-style clip, then walks to within 140 in. After 4 s without contact it wanders again. Turn it off with `ReactToPlayer`.
- The console logs one line per model: bones, skinned, and `N/M animations baked`, plus a warning naming any clip that fails to match.

## Ground monster behaviour

`Code/Script/SomaBehavior.cs` holds one profile per creature (senses, speeds, stare/search times) taken from
`script/agents/agent_*.hps`, and `SomaHunter`, the shared brain: wander, hear and investigate, spot and stare, hunt,
lose the player and search, give up. It now drives FlesherRoss (flickers in and out of view), ThetaConstruct, ConstructCrawler, FixedHuman and Robot_Upsilon_Transformers
(always follows). Types without a profile keep the plain wander and notice behaviour.

Attacks: after a short wind up the player takes damage through `IDamageable` (35 per hit, stepping back dodges it).
Not ported: doors, patrol tracks, music and barks, and the map-driven global functions. Hearing is approximated from
how fast the player moves. Swim bots are not covered yet.

## Robothead (`Code/Script/SomaRemade.cs`)

Port of `agent_remade.hps`:

- **Idle:** hidden until the player is within 18.5 m or looks her way; goes back to it beyond 23 m when unseen (`VanishWhenFar`).
- **Dormant:** wakes through stages 1-3 (`dormant_awaken_stage0X`) from closeness, noise and seen movement, and calms down
  again. Stage 4 plays `awakens`, then Aggressive. Crouching is quiet, walking is noticed, sprinting nearby wakes her.
- **Aggressive:** fast walk (`walk_agressive`) at the player; keeping in sight starts the Hunt, 5 s out of sight starts a Search.
- **Hunt:** runs at 6.2 m/s and hits within 1.8 m for 30 health, then ignores the player for `RecoverTime` (6 s) and searches.
- **Search / Investigate:** closes in around the player, follows noises, falls asleep again when the player is gone.
- Shooting her while dormant or searching makes her aggressive (stands in for `HitByProp`).

Not ported: screen distortion, doors, Retreat, flashlight, Safe Mode behaviour.


## Creature brains (`Code/Script/SomaBrain.cs` and one file each)

Ported from the agent scripts. Detection ranges are the scripts' own. None of this has been run in game by the author.

- **Deepsea suit** (`SomaDiver.cs`): drifts near you; once it notices you it advances only while you look away, though
  staring too long makes it creep anyway. Standing still beside it or coming within 1.75 m sets it charging. 65 damage.
- **Flesher** (`SomaFlesher.cs`): teleports. Looking at it starts a stare and a rising tone while it jumps closer; look
  away to shake it, keep looking and it hunts, teleporting as it comes. `TeleportChance` above 1 makes it jump more.
- **Proxy / Akers** (`SomaPuppet.cs`): hunts by noise and proximity, charges where it last sensed you, then searches,
  wanders off and vanishes (`HideMin`/`HideMax`, 20-45 s; the script uses 100-140). `CanHide` turns that off.
- **Infected robot** (`SomaRobot.cs`): stops and watches, follows if you walk away, hunts if you run or come close.
- Health: deepsea suit 600, Proxy 350, Akers 450, Johan Ross 666, Robothead 300, infected robot 500, Flesher 250.
- Proxy, Flesher and infected robot hit for 45. NPCs need respawning after an update.

Not ported: screen distortion, doors, the robot's headlight and the kill camera sequences.

## Audio

Read straight from the installed game; nothing is extracted to disk.

- `SomaFsb.cs`: FSB4 and FSB5 banks (Vorbis, MPEG, IMA ADPCM, PCM).
- `SomaVorbis.cs` / `SomaVorbisHeaders.cs`: FMOD strips Vorbis headers from FSB5; these rebuild an `.ogg`.
  The header table comes from vgmstream (ISC licence, notice in the file).
- Mix: voices use a gentler distance falloff than the engine default, all positional sounds carry 20% further,
  and stingers play at 0.3. Looping music that fails to load whole is streamed with `MusicPlayer`.
- Robothead sleeps to heavy, quick and erratic breathing and giggles; she chases with `loud_scream`. Stage barks are split
  by ear: stage 1 `stage01_*`, stage 2 `stage03_001` to `009`, stage 3 `stage03_010`. The old `idle_cry` and `idle_scream` takes are never played.
- Robothead is tuned above the script: 60% quicker to notice and from 60% further, calms down 15% slower, never skips a stage
  (each lasts at least 2.5 s, or 1 s if you sprint close) and searches for 45 s.
- Robothead plays `NPC_robotheadgirl_sighting1-5` when she comes into view and `scare1-5` when she wakes angry.
- `SomaFdp.cs`: FMOD Designer projects, mapping event paths to waveforms.
- `SomaAudio.cs`: playback, plus the priority-based music (`SomaMusic`).
- `SomaVoice.cs`: each creature's barks, one-shots and music, taken from its agent script.
- Sound events attached to animations in the `.ent` (footsteps) play from `SomaNpcAnimator`.

Problems are logged once each with the `[SOMA AUDIO]` tag.

## Senses and fighting

`SomaSenses.cs` is shared by every creature: targets and noises are collected once, a few times a second.

- Footsteps (players and other NPCs; crouching is silent), jump landings and gunfire are heard. Gunfire is the
  engine's `gunshot` stimulus, so melee weapons and tools don't count. `SomaSenses.QuietWeapons` names extra
  weapon classes to ignore.
- Hurting a creature sends it straight after the attacker.
- SOMA creatures are in the `monster` faction. Other NPCs with no opinion about them are made hostile.
- NPCs need respawning after an update: the collider tag and eye height are part of the prefab.

## Maps (`Code/Maps/`)

Every `maps/**/*.hpm` is registered as a scene and built when it's loaded; nothing is converted ahead of time.

- `SomaMapData.cs` reads the `.hpm_*` tracks (no s&box types). `SomaMapMesh.cs` makes plane and decal triangles.
  `SomaMapLoader.cs` builds the scene. `SomaMapSound.cs` plays placed sounds.
- In: terrain, static objects (triangle collision), entities, `.ent` point and spot lights, planes, decals, detail meshes,
  map lights, fog, sounds, player starts, and objects the map script hides in `OnStart`.
- Audio (`SomaMapAudio.cs`, `SomaMapAmbience.cs`): see Map audio below.
- Not yet: terrain blend layers and undergrowth, particles, billboards, lens flares, skybox, color grading, exposure areas, liquids, triggers,
  map scripts, NPC spawning (agents are placed as still models), `.nodes`.
- Terrain (`SomaMapTerrain.cs`) is a mesh built from `.hpm_Terrain_heightmap.dds`, in 64 cell chunks with collision. Flat ground uses the base material and steep slopes the rock one; the painted blend layer isn't used yet.
- Box lights are averaged into one ambient light. `LightBrightness` and `AmbientBrightness` in `SomaMapLoader` are guesses.
- Entity collision is static (`DynamicProps = false`).
- Built for API 40 (December 2026). Nothing here uses `StreamReader`, which was a compiler wrapper before API 39.
- Not run in s&box. The parser was tested on `00_01_apartment`; the scene builder was only compiled against stand-in types.

## Materials (`SomaMaterials.cs`, `SomaDds.cs`)

- Every `.mat` is read for its Diffuse, NMap, Specular, Illumination and Alpha units and its `Type`/`BlendMode`.
- `SomaDds` decodes DDS on the CPU so channels can be repacked. The complex shader reads one normal texture: hemi-octahedral normal in R/G and roughness in B. HPL's normal map and specular gloss (alpha, inverted) are combined into it. The Illumination map is used as the emission as-is (`F_SELF_ILLUM`, scaled by `IlluminationBrightness`, not multiplied by albedo).
- Unused slots (AO, roughness, normal) are set explicitly; unset ones show the engine checkerboard. SOMA has no baked AO.
- `Type="translucent"` (glass) is see-through at `GlassOpacity` (no refraction); materials with an Alpha unit (hair) are alpha-tested and two-sided at `AlphaCutoff`; decals blend by alpha.
- Tunables at the top of the material code: `GlassOpacity`, `AlphaCutoff`. Untested in s&box.

## Map audio

- Placed `Sound` objects loop at their position, as before.
- `Soundscape` areas: the box the camera is in (highest `Prio` wins) plays its `BG_Sound` as a 2D loop, fading with `BG_FadeInTime` and `BG_FadeOutTime`. Sounds named in `SoundEnt_InNames` only play inside it, and `SoundEnt_OutNames` only outside it. Reverb and `SoundPrefix` are ignored.
- The `.hps` script is scanned, not run. Looped `Sound_CreateAtEntity` calls made directly in `OnStart` play at the named object. Timer functions that play `<project>/amb/...` sounds at a non-player object are scheduled (first delay, then each `Map_AddTimer` they set), which covers the apartment's neighbours and music above. Story sounds (phone, taps, doors) are not played.
- Look for `[SOMA MAP] Soundscape: <name>` in the console as you move between rooms. If an event is missing from your install the console says so once.

## Physics props

- Each `.ent` lists its bodies (with `Mass`) and joints; each placed entity can also carry `StaticPhysics`.
- An entity becomes a physics prop when it has exactly one body with mass, no joints, no skeleton, and the map doesn't pin it with `StaticPhysics`. Mass and damping come from the `.ent`. Everything else keeps solid static collision.
- Props start asleep (`PropsStartAsleep`) so stacked objects don't burst apart on load; they wake when touched. Set `DynamicProps` to false in `SomaMapLoader.cs` to turn this off.
- Doors and drawers have hinge or slider joints and stay solid. Making them swing needs a joint per .ent, which isn't done.
- The console prints `[SOMA MAP] N physics props` on load.

## Collision shapes

- Entity physics uses the Box, Cylinder, Capsule and Sphere shapes listed in the `.ent` (one hull each), not one hull around the whole mesh. Models with no usable shapes fall back to the old hull.
- Light brightness is compressed above 2 and scaled by `LightBrightness` (0.4); ambient by `AmbientBrightness` (0.3). Both are guesses, tune by eye.


## Character effects (SomaEffects)

HPL scripts scale everything that glows on a character with `SetEffectBaseColor` / `FadeEffectBaseColor`. `SomaEffects` does the same for the self-illumination of a character's materials (on per-character copies). Use `Set( level )` and `Fade( level, seconds )`.

Remade (from `agent_remade.hps`):

| Script moment | Call |
|---|---|
| Dormant enter | `Set( 0.1f )` |
| Dormant awake stage change | `Fade( 0.1f + 1.4f * stage / 4f, 1f )` |
| Aggressive enter | `Fade( 1.5f, 1f )` |
| Search enter | `Fade( 1.5f, 1f )` |

`SomaRemade` (in `Code/Script/`) adds `SomaEffects` itself and makes those calls. Untested in s&box. Eye point lights are not created yet.

## NPC lights and glow boost

- `SomaNpcLights` builds the PointLight and SpotLight entries from an entity's `.ent`, following the bones they are attached to (the bone's origin; the .ent offsets are not applied). Strength is the entity brightness x `SomaNpcLights.LightGain` (3) x the effect level. Point radii are widened by `RadiusGain` (2). Billboards (halos) and lens flares are not ported.
- `SomaEffects.EmissionGain` (3) boosts the glow of every character. Tune these three numbers.
- Infected robot: the head lamp follows `agent_infected_robot.hps` (0.25 unnoticed, up to 3x the first-notice flash once noticed).
- Flesher: its effect colour rises while you stare back (the script uses 1 + 15 x video distortion; here 1 + 5 x the stare build-up).
- Robothead transition clips play to the end before the next pose or the awakening starts. Being shot cancels them and goes straight to Hunt.

## Character fixes (2026-12-22)

- **Flesher "meat lump"**: Collada joint names containing spaces ("Bip001 Pelvis") were split into separate tokens, so every joint and inverse-bind index was off. `Collada.cs` now regroups the tokens against the node names (69 of 69 joints resolve).
- **Maintenance Infected "noodle"**: the rig's parent node carries a 0.01 scale (cm to m). Bones can't carry scale, so every vertex collapsed onto its bone. Scale is now stripped from each animated node's world matrix.
- **Sideways Infected/Flesher**: `MeshRotationOffset` / `MeshPositionOffset` from the `.ent` are now baked into the animation root (checked on the real files: the left-right body axis now matches the bind pose).
- **Puppet (Akers/Proxy) walk loop**: the walk clip holds one ~1.9 s cycle, a pause, then a second burst. Looping clips now use the first cycle only (`SomaAnimMath.LoopPeriod`), and constant-key tails are trimmed. Check the log for "trimmed from".
- **Lights**: NPC lights were created in the prefab factory and lost when the prefab was serialized. `SomaNpcLights` now stores its definitions as a `[Property] string[]` and builds the lights in `OnStart`.
- **MeshScaleOffset** (Flesher 1.25, Puppet 1.215) scales the visible model only, not the collision capsule. Set `SomaNpcFactory.UseMeshScale = false` to turn it off.

Nothing here has been run inside s&box. It was checked against your real DAE files with a console harness and stub compile only.

## Worker and Leviathan animation fixes (2026-12-27)

- **Worker "model in the sky"**: the mesh is in metres but its clips are in centimetres, so every bone moved 100 times too far. Clip translations are now scaled by clip unit / mesh unit.
- **Clip range**: `.dae_anim` files store their real start and end time in the scene's FCOLLADA extra (Leviathan swim 0.03 to 1.0 s, Worker idle 2.53 to 3.5 s, Puppet walk 0.03 to 1.9 s). The importer now uses that range, and looping clips whose last key repeats the first are baked as seamless loops. Without a range it falls back to the earlier tail trimming.
- The SwimBot brains (Leviathan, Worker, Kate) are not in this build yet.

## Swimmers: Leviathan, Worker, Kate (2026-12-27)

Swimmers now get the same NPC parts as the walkers (`SomaNpc`: health, damage, the monster faction, so they are
hostile to players and other NPC kinds) and a brain of their own. They still fly with `SomaCharMover.Use3DMovement`;
their `NavMeshAgent` is added but disabled.

| Creature | Picked by | Health | Brain |
|---|---|---|---|
| Leviathan | file name contains `leviathan` | 1350 | `SomaLeviathan` (Script/SomaSwimmers.cs) |
| Worker (Worker_Medium_Infected) | entity type `Agent_Construct_Worker` | 200 | `SomaWorker` |
| Kate | file name has a word starting `kate` (`agent_swimbot_kate`, `katebot_02` ...) | 150 | `SomaKate` |

- **Leviathan** circles the player (the script's attraction, catch-up and height logic), builds up while the player is
  noticed in the open (10 s, sometimes 5), then charges, dashing straight in when close and facing. Barks come from the
  `NPC_Creatures_Vocalisations_Leviathan` bank by sample name (`leviathan_search_`, `leviathan_hunt_0`, `leviathan_hunt_intense_`).
  After a hit it screeches (`lev_pickup_screech_01`, `lev_pickup_simon_impact_01`) and backs off for five seconds.
  The capture sequence is not ported.
- **Worker** is always aggressive: wander, investigate noises, stare, stalk at 6 to 10 m (getting more tempted), hunt.
  Its voice is loose .ogg files, so there are two spawnable copies: the normal prefab path is the Upsilon Outside voice
  (`lang/eng/voices/01_03_upsilon_outside`, `robottalk_scavenge_<subject>_NNN_...`), and `<name>_curie.prefab` is the
  Curie Outside voice (`02_01_ms_curie_outside`, `AgentBark_attack_<subject>_NNN_...`). `SomaWorkerVoices.cs` holds both.
- **Kate** is friendly: wanders and talks, follows and hovers near the player, bolts and cowers if shot.
- Look for `[SOMA] ... swimmer brain` and `[SOMA AUDIO] <folder> / <prefix>: N files` in the console.
- Known limits: melee uses the shared `SomaBrain.Attack` (vertical reach 72 units), the animator needs a swim clip, and
  none of this has run in s&box yet.

Swimmer fixes: swimmers no longer get a NavMeshAgent or NavigationLayer (the kinematic ground movement was dropping them to
the floor) and their Rigidbody has gravity off. `SomaNpcAnimator.MoveSpeedAnimMul` is HPL's SetMoveSpeedAnimMul; the
Leviathan uses 0.35 as its script does, so its swim clip no longer plays at 4x.
