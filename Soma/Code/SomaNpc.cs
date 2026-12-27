using System;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;
using Sandbox.Npcs.Schedules;

namespace Soma;

/// <summary>
/// Assembles the GameObject for a SOMA agent prefab. Settings come from the entity's UserDefinedVariables
/// (CharBodySize, CharMover_*Anim, HeadTracker_*), mirroring what Agent_Humanoid(_NPC).hps / Agent_SwimBot.hps do on load.
/// </summary>
static class SomaNpcFactory
{
	/// <summary>Apply the .ent's MeshScaleOffset (Flesher 1.25, Puppet 1.215) to the visible model, as HPL does. Set false to ignore it.</summary>
	public static bool UseMeshScale = true;

	const float M = SomaEntity.Metre;

	/// <summary>The creature name the brain and health tables use for the swimmers.</summary>
	public static string SwimmerName( SomaEntity ent ) => ent.IsKate ? "Kate" : ent.IsLeviathan ? "Leviathan" : ent.IsWorker ? "Worker" : null;

	/// <param name="variant">Which duplicate of the entity this is (the Worker has two voice sets), or null.</param>
	public static GameObject Create( Model model, SomaEntity ent, string variant = null )
	{
		var root = new GameObject( true, variant == null ? ent.Title : $"{ent.Title} ({SomaWorkerVoices.LabelOf( variant )})" ) { NetworkMode = NetworkMode.Object };
		root.Tags.Add( "npc", "removable" );

		// CharBodySize is "width height depth" in metres; fall back to the model bounds. SOMA origins sit at the feet.
		var body = ent.VarVec3( "CharBodySize" );
		var size = model.Bounds.Size;
		var height = body is { } b ? b.y * M : MathF.Max( size.z, 24f );
		var radius = body is { } b2 ? MathF.Min( b2.x, b2.z ) * 0.5f * M : Math.Clamp( MathF.Max( size.x, size.y ) * 0.3f, 8f, 48f );

		var swim = ent.IsSwimmer;

		// Keep the instances AddComponent returns: GetComponent finds nothing while the prefab scene is disabled.
		var agentComp = root.AddComponent<SomaAgent>();
		SensesLayer sensesLayer = null;
		SomaNpc npc = null;

		// Swimmers get the same NPC parts as the walkers (health, damage, factions) but never use the navmesh.
		{
			root.AddComponent<AnimationLayer>();
			var rb = root.AddComponent<Rigidbody>();
			rb.Gravity = !swim; // swimmers float
			rb.AngularDamping = 2;
			rb.LinearDamping = 0.5f;
			rb.EnableImpactDamage = false;
			rb.Locking = new() { Pitch = true, Roll = true };
			rb.MotionEnabled = false;

			npc = root.AddComponent<SomaNpc>();
			npc.DisplayName = ent.Title;
		}

		if ( npc.IsValid() ) npc.EyeHeight = height * 0.9f; // where others look at and aim for

		var modelObject = new GameObject( root, true, "model" );
		if ( UseMeshScale && ent.VarVec3( "MeshScaleOffset" ) is { } meshScale )
		{
			var uniform = (meshScale.x + meshScale.y + meshScale.z) / 3f;
			if ( uniform > 0.1f && MathF.Abs( uniform - 1f ) > 0.001f ) modelObject.LocalScale = Vector3.One * uniform;
		}

		var renderer = modelObject.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		if ( npc.IsValid() ) npc.Renderer = renderer;
		Log.Info( $"[SOMA] NPC {ent.Title}: {ent.Lights.Count} lights, mesh offsets rot {ent.VarVec3( "MeshRotationOffset" )} scale {ent.VarVec3( "MeshScaleOffset" )}" );
		if ( ent.Lights.Count > 0 ) root.AddComponent<SomaNpcLights>().Setup( ent, renderer );

		if ( !swim )
		{
			var agent = root.AddComponent<NavMeshAgent>();
			agent.Radius = radius;
			agent.Height = height;
			agent.Acceleration = 2000;
			// This prefab is assembled while its GameObject is disabled. Set this explicitly
			// rather than relying on the NavMeshAgent default or a later component setup.
			agent.UpdatePosition = true;
			agent.UpdateRotation = false; // SomaCharMover rotates the visual child itself.
			// BaseNpc schedules (wander, idle ...) move the character through NavigationLayer and see through SensesLayer.
			// Without them the NPC animates but never walks or notices anyone.
			var walkSpeed = MathF.Max( 60f, ent.VarFloat( "Movement_ForwadSpeed", 1f ) * M );
			var navigation = root.AddComponent<NavigationLayer>();
			navigation.RunSpeed = walkSpeed;
			// SOMA's root Rigidbody is deliberately non-simulated. Use the navmesh's
			// kinematic movement mode so NavigationLayer, not a physics body, moves it.
			navigation.MovementMode = NavigationLayer.MovementModes.Kinematic;
			sensesLayer = root.AddComponent<SensesLayer>();
			sensesLayer.SightRange = 1200f;
			sensesLayer.HearingRange = 600f;
			sensesLayer.FieldOfView = 140f;
			root.AddComponent<SpeechLayer>();
		}

		var collider = new GameObject( root, true, "collider" );
		collider.Tags.Add( "npc" ); // not "playercontroller": bullet and melee traces skip that
		var box = collider.AddComponent<BoxCollider>();
		box.Center = Vector3.Up * (height * 0.5f);
		box.Scale = new( radius * 2, radius * 2, height );

		// ---- Char mover (Agent_Humanoid.hps / Agent_SwimBot.hps SetupAfterLoad)
		var mover = root.AddComponent<SomaCharMover>();
		mover.TurnMinBreakAngle = 40f * MathF.PI / 180f;
		mover.TurnBreakMul = 0f;
		mover.TurnSpeedMul = 3f;
		mover.TurnMaxSpeed = 4f;
		mover.BodyRadius = radius;

		if ( swim )
		{
			mover.Use3DMovement = true;
			mover.MaxSpeed3D = 2f * M;
			mover.PitchAmount = 0.3f;
			mover.BankingActive = true;
			mover.BankingAngleMul = 0.3f;
			mover.BankingMaxAngle = 45f * MathF.PI / 180f;
			mover.BankingSpeedMul = 3f;
			mover.BankingMaxSpeed = 1f;
			mover.WallLookAhead = 2.5f * M;
			mover.WallStrength = 8f;
			mover.WallAvoidance = true;
			root.AddComponent<SomaSwimBot>();
		}
		else
		{
			// Movement_ForwadSpeed (sic) is metres per second; state 1 is a run at three times that.
			var forward = ent.VarFloat( "Movement_ForwadSpeed", 1f ) * M;
			mover.SpeedStates = new[] { forward, forward * 3f };
			mover.WallAvoidance = false;
			mover.SetSpeedState( 0 );
		}

		root.AddComponent<SomaPathfinder>();
		root.AddComponent<SomaBarkMachine>();

		// ---- Head tracker (HeadTracker_* variables)
		var head = root.AddComponent<SomaHeadTracker>();
		head.Renderer = renderer;
		head.BoneNames = ent.VarList( "HeadTracker_Bones" );
		head.BoneMuls = ent.VarList( "HeadTracker_BoneMuls" ).Select( v => float.TryParse( v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f ) ? f : 1f ).ToArray();
		head.SpeedMul = ent.VarFloat( "HeadTracker_SpeedMul", 1f );
		head.MaxSpeed = ent.VarFloat( "HeadTracker_MaxSpeed", 1f );
		head.MaxAngle = ent.VarFloat( "HeadTracker_MaxAngle", 45f );
		head.Tracking = head.BoneNames.Length > 0 && !swim;

		// ---- Animation (CharMover_*Anim variables)
		var animator = root.AddComponent<SomaNpcAnimator>();
		animator.Renderer = renderer;
		animator.Head = head;
		animator.IdleSequence = Pick( ent, "CharMover_IdleAnim", new[] { "idle", "stand", "wait" } ) ?? (ent.Animations.Count > 0 ? ent.Animations[0].Name : null);
		animator.WalkSequence = Pick( ent, "CharMover_WalkAnim", new[] { "walk" } );
		animator.RunSequence = Pick( ent, "CharMover_RunAnim", new[] { "run", "sprint" } );
		if ( swim )
		{
			// Swimmers have no walk cycle: the swim or drive clip does the job (Leviathan: swim and rush).
			animator.WalkSequence ??= ent.FindAnimation( "swim", "drive_fwd", "drive", "fwd" );
			if ( ent.IsLeviathan ) { animator.RunSequence ??= ent.FindAnimation( "rush" ); animator.MoveSpeedAnimMul = 0.35f; }
		}
		animator.BackwardSequence = Pick( ent, "CharMover_BackwardAnim", new[] { "backward" } );
		animator.IdleExtraPrefix = ent.Var( "CharMover_IdleExtraAnim" );
		animator.IdleExtraNames = ent.Animations.Select( a => a.Name ).Where( n => !string.IsNullOrEmpty( animator.IdleExtraPrefix ) && n.StartsWith( animator.IdleExtraPrefix, StringComparison.OrdinalIgnoreCase ) ).ToArray();
		animator.IdleExtraMinWait = ent.VarFloat( "CharMover_IdleExtraMinWait", 4f );
		animator.IdleExtraMaxWait = ent.VarFloat( "CharMover_IdleExtraMaxWait", 10f );
		animator.IdleExtraPausesHead = ent.VarBool( "CharMover_IdleExtraPauseProcedural", true );
		if ( npc.IsValid() ) npc.NoticeAnimation = ent.FindAnimation( "hear", "notice", "alert", "see" );
		animator.SpeedNames = ent.Animations.Select( a => a.Name ).ToArray();
		animator.SpeedValues = ent.Animations.Select( a => MathF.Abs( a.Speed ) ).ToArray();

		// ---- Hostile ground agents: numbers from the creature's own script (agent_deepsea_suit.hps and friends).
		var byType = swim ? null : SomaBehaviorProfiles.For( ent.EntityType );
		var profile = byType ?? (swim ? null : SomaBehaviorProfiles.ForFile( ent.Path ));
		Log.Info( $"[SOMA] {ent.Title}: entity type '{ent.EntityType}' -> profile '{byType?.Name ?? "none"}'{(byType == null && profile != null ? $", by file name '{profile.Name}'" : "")} (swim={swim})" );
		if ( profile?.Name == "Remade" && npc.IsValid() )
		{
			var remade = root.AddComponent<SomaRemade>();
			remade.WalkSpeedMul = ent.VarFloat( "WalkSpeedMul", 1f );
			remade.RunSpeedMul = ent.VarFloat( "RunSpeedMul", 1f );
			remade.AttackDamage = ent.VarFloat( "AttackDamage", 0.3f ) * 100f;

			agentComp.SightRange = profile.Sight * M;
			agentComp.SightFov = profile.Fov;
			agentComp.HearingRange = profile.HearDistance * M;
			agentComp.DetectionMemory = 1f;
			mover.SpeedStates = remade.Speeds;
			mover.SetSpeedState( 0 );
			animator.WalkToRun = profile.WalkToRun * M;
			animator.RunToWalkMul = profile.RunToWalk / profile.WalkToRun;
			animator.WalkSequence = ent.FindAnimation( "walk_search" ) ?? animator.WalkSequence;
			npc.ReactToPlayer = false;
			profile = null; // not a generic hunter
		}

		// ---- Health, and the creatures with their own brains
		var creature = SwimmerName( ent ) ?? profile?.Name ?? byType?.Name ?? SomaBehaviorProfiles.ForFile( ent.Path )?.Name;
		var akers = creature == "Puppet" && (ent.VarBool( "IsAkers", false ) || ent.Path.Contains( "akers", StringComparison.OrdinalIgnoreCase ));
		if ( npc.IsValid() && HealthFor( creature, akers ) is var health && health > 0f )
		{
			npc.Health = health;
			npc.MaxHealth = health;
		}

		if ( swim && npc.IsValid() ) AddSwimBrain( root, ent, variant, npc, agentComp, mover, sensesLayer );

		SomaBrain brain = !npc.IsValid() || swim ? null : profile?.Name switch
		{
			"DeepseaSuit" => root.AddComponent<SomaDiver>(),
			"Flesher" => root.AddComponent<SomaFlesher>(),
			"Puppet" => root.AddComponent<SomaPuppet>(),
			"InfectedRobot" => root.AddComponent<SomaRobot>(),
			_ => null,
		};
		if ( brain != null )
		{
			brain.WalkSpeedMul = ent.VarFloat( "WalkSpeedMul", 1f );
			brain.RunSpeedMul = profile.Name == "InfectedRobot" ? 1f : ent.VarFloat( "RunSpeedMul", 1f ); // its run is fixed
			brain.AttackDamage = profile.Name == "DeepseaSuit" ? 65f : 45f;
			if ( brain is SomaFlesher flesher ) flesher.TeleportChance = ent.VarFloat( "TeleportChanceModifier", 1f );
			if ( brain is SomaPuppet puppet ) puppet.IsAkers = akers;

			agentComp.SightRange = profile.Sight * M;
			agentComp.SightFov = profile.Fov;
			agentComp.HearingRange = M; // noises are heard through SomaPerception; this is only "right on top of it"
			agentComp.DetectionMemory = 1f;
			if ( sensesLayer.IsValid() ) { sensesLayer.SightRange = profile.Sight * M; sensesLayer.FieldOfView = MathF.Min( profile.Fov, 360f ); }
			mover.SpeedStates = brain.Speeds;
			mover.SetSpeedState( 0 );
			var (walkToRun, runToWalk) = brain.Gait;
			animator.WalkToRun = walkToRun * M;
			animator.RunToWalkMul = runToWalk / walkToRun;
			npc.ReactToPlayer = false;
			profile = null;
		}

		SomaHunter hunter = null;
		var step = "start";
		if ( profile != null && npc.IsValid() )
		try
		{
			step = "1: agentComp.SightRange = profile.Sight * M;";
			agentComp.SightRange = profile.Sight * M;
			step = "2: agentComp.SightFov = profile.Fov;";
			agentComp.SightFov = profile.Fov;
			step = "3: agentComp.HearingRange = profile.HearDistance * ";
			agentComp.HearingRange = profile.HearDistance * M;

			step = "4: if ( sensesLayer.IsValid() ) { sensesLayer.Sight";
			if ( sensesLayer.IsValid() ) { sensesLayer.SightRange = profile.Sight * M; sensesLayer.FieldOfView = MathF.Min( profile.Fov, 360f ); }

			step = "5: mover.SpeedStates = SomaHunter.SpeedsFor( profil";
			mover.SpeedStates = SomaHunter.SpeedsFor( profile );
			step = "6: mover.SetSpeedState( 0 );";
			mover.SetSpeedState( 0 );

			step = "7: animator.WalkToRun = profile.WalkToRun * M;";
			animator.WalkToRun = profile.WalkToRun * M;
			step = "8: animator.RunToWalkMul = profile.RunToWalk / prof";
			animator.RunToWalkMul = profile.RunToWalk / profile.WalkToRun;

			step = "9: hunter = root.AddComponent<SomaHunter>();";
			hunter = root.AddComponent<SomaHunter>();
			step = "10: hunter.Profile = profile;";
			hunter.Profile = profile;
			step = "11: hunter.NoticeAnimation = ent.FindAnimation( 'hea";
			hunter.NoticeAnimation = ent.FindAnimation( "hear", "notice", "alert", "see" );
			step = "12: hunter.AttackAnimation = ent.FindAnimation( 'att";
			hunter.AttackAnimation = ent.FindAnimation( "attack", "kill", "grab" );
			step = "13: npc.ReactToPlayer = false; // the hunter owns re";
			npc.ReactToPlayer = false; // the hunter owns reactions now
			step = "14: Log.Info( $'[SOMA] {ent.Title}: behaviour '{prof";
			Log.Info( $"[SOMA] {ent.Title}: behaviour '{profile.Name}' (sight {profile.Sight} m, fov {profile.Fov}, run {profile.Run} m/s)" );
		}
		catch ( Exception e )
		{
			// Never let the behaviour layer invalidate the prefab; the NPC still spawns with the plain wander.
			Log.Warning( $"[SOMA] {ent.Title}: behaviour setup failed at step [{step}]: {e.GetType().Name} {e.Message}" );
			if ( hunter.IsValid() ) hunter.Destroy();
			if ( npc.IsValid() ) npc.ReactToPlayer = true;
		}

		// ---- Voice, music and loop sounds
		var voice = root.AddComponent<SomaVoice>();
		voice.Creature = SwimmerName( ent ) ?? byType?.Name ?? SomaBehaviorProfiles.ForFile( ent.Path )?.Name ?? (swim ? "SwimBot" : "");


		// Sounds the .ent attaches to its animations (footsteps, foley).
		var events = ent.Animations.Where( a => a.Speed >= 0 )
			.SelectMany( a => (a.Events ?? new()).Where( e => e.Type != null && e.Type.Contains( "Sound", StringComparison.OrdinalIgnoreCase ) && !string.IsNullOrWhiteSpace( e.Value ) )
				.Select( e => (a.Name, e.Time, e.Value) ) )
			.ToArray();
		animator.EventClips = events.Select( e => e.Name ).ToArray();
		animator.EventTimes = events.Select( e => e.Time ).ToArray();
		animator.EventSounds = events.Select( e => e.Value.Replace( ".snt", "" ) ).ToArray();
		if ( events.Length > 0 ) Log.Info( $"[SOMA] {ent.Title}: {events.Length} animation sound events" );

		return root;
	}

	/// <summary>Leviathan, Worker and Kate: swimmers with their own brains.</summary>
	static void AddSwimBrain( GameObject root, SomaEntity ent, string variant, SomaNpc npc, SomaAgent agentComp, SomaCharMover mover, SensesLayer sensesLayer )
	{
		SomaBrain brain;
		float sight, fov;

		if ( ent.IsKate ) { brain = root.AddComponent<SomaKate>(); sight = 20f; fov = 200f; }
		else if ( ent.IsLeviathan ) { brain = root.AddComponent<SomaLeviathan>(); sight = 40f; fov = 230f; }
		else if ( ent.IsWorker )
		{
			var worker = root.AddComponent<SomaWorker>();
			var set = SomaWorkerVoices.Get( variant );
			worker.VoiceFolder = set.Folder;
			worker.VoicePrefix = set.Prefix;
			brain = worker;
			sight = 25f; fov = 160f;
		}
		else return;

		brain.WalkSpeedMul = ent.VarFloat( "WalkSpeedMul", 1f );
		brain.RunSpeedMul = ent.VarFloat( "RunSpeedMul", 1f );

		agentComp.SightRange = sight * M;
		agentComp.SightFov = fov;
		agentComp.HearingRange = M;
		agentComp.DetectionMemory = 1f;
		if ( sensesLayer.IsValid() ) { sensesLayer.SightRange = sight * M; sensesLayer.FieldOfView = MathF.Min( fov, 360f ); }
		mover.SpeedStates = brain.Speeds;
		mover.SetSpeedState( 0 );
		npc.ReactToPlayer = false;
		Log.Info( $"[SOMA] {ent.Title}: swimmer brain {brain.GetType().Name}{(variant != null ? $", voice set '{variant}'" : "")}" );
	}

	/// <summary>Zero keeps the engine's default.</summary>
	static float HealthFor( string creature, bool akers ) => creature switch
	{
		"DeepseaSuit" => 600f,
		"Puppet" => akers ? 450f : 350f,
		"FlesherRoss" => 666f,
		"Remade" => 300f,
		"InfectedRobot" => 500f,
		"Flesher" => 250f,
		"Leviathan" => 1350f,
		"Worker" => 200f,
		"Kate" => 150f,
		_ => 0f,
	};

	/// <summary>The animation named by an entity variable if it exists, otherwise the first one matching a keyword.</summary>
	static string Pick( SomaEntity ent, string variable, string[] keywords )
	{
		var named = ent.Var( variable );
		if ( named.Length > 0 )
		{
			var hit = ent.Animations.FirstOrDefault( a => string.Equals( a.Name, named, StringComparison.OrdinalIgnoreCase ) );
			if ( hit != null ) return hit.Name;
		}
		return ent.FindAnimation( keywords );
	}
}

/// <summary>A SOMA character (Agent_Humanoid_NPC.hps). Wanders until a script takes control.</summary>
public sealed class SomaNpc : BaseNpc
{
	/// <summary>True while scripted movement or animation owns the character; stops the idle wander.</summary>
	public bool ScriptControlled
	{
		get => Agent.IsValid() && Agent.ScriptControlled;
		set { if ( Agent.IsValid() ) Agent.ScriptControlled = value; }
	}

	public string VoiceName { get; set; } = "";
	public bool CanBeTalkedTo { get; set; } = true;
	public bool IsTalking { get; set; }
	public string MainAnimation { get; private set; } = "";
	public bool HasMainAnimation => !string.IsNullOrEmpty( MainAnimation );

	public string Emotion { get; private set; }
	public float EmotionWeight { get; private set; }
	TimeUntil emotionEnd;

	SomaAgent Agent => GetComponent<SomaAgent>();
	SomaNpcAnimator Animator => GetComponent<SomaNpcAnimator>();

	// ---- Reaction to the player (stand-in for the map scripts that drive SOMA monsters)
	[Property] public string NoticeAnimation { get; set; }
	[Property] public bool ReactToPlayer { get; set; } = true;
	[Property] public float ApproachStopDistance { get; set; } = 140f;

	enum Reaction { None, Noticing, Approaching }
	Reaction reaction;
	TimeSince sinceSeen;
	TimeUntil nextRepath;

	/// <summary>Monsters: hostile to players and every other kind of NPC, friendly to each other.</summary>
	public override string Faction => Sandbox.Npcs.Factions.Monster;

	protected override void OnDamaged( IDamageable.DamageEvent e )
	{
		base.OnDamaged( e );

		var attacker = e.Instigator;
		if ( !attacker.IsValid() || attacker == GameObject || attacker.GetComponent<SomaNpc>().IsValid() ) return;

		SetRelationship( attacker, Sandbox.Npcs.Disposition.Hostile );
		GetComponent<SomaRemade>()?.OnAttacked( attacker );
		GetComponent<SomaBrain>()?.OnAttacked( attacker );
		GetComponent<SomaHunter>()?.OnAttacked( attacker );
	}

	protected override BaseSchedule SelectSchedule()
	{
		// A hunter runs its own wander, so BaseNpc never queues a competing one.
		if ( ScriptControlled || reaction != Reaction.None || GetComponent<SomaHunter>().IsValid() || GetComponent<SomaRemade>().IsValid() || GetComponent<SomaBrain>().IsValid() ) return GetSchedule<IdleSchedule>();

		var wander = GetSchedule<WanderSchedule>();
		wander.Radius = 300;
		return wander;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Emotion != null && emotionEnd ) { Emotion = null; EmotionWeight = 0; }
		if ( ReactToPlayer ) UpdateReaction();
	}

	void UpdateReaction()
	{
		var agent = Agent;
		var mover = GetComponent<SomaCharMover>();
		var camera = Scene.Camera;
		if ( !agent.IsValid() || !mover.IsValid() || !camera.IsValid() || ScriptControlled ) return;

		var player = camera.WorldPosition;

		if ( agent.PlayerDetected ) sinceSeen = 0;

		switch ( reaction )
		{
			case Reaction.None:
				if ( !agent.PlayerDetected ) break;
				reaction = Reaction.Noticing;
				// Turn to face the player and play the notice clip ("hear_player"), then walk over.
				mover.TurnToPos( player );
				if ( Animator.IsValid() && Animator.HasAnimation( NoticeAnimation ) )
					Animator.PlayExtra( NoticeAnimation, () => { if ( reaction == Reaction.Noticing ) reaction = Reaction.Approaching; } );
				else
					reaction = Reaction.Approaching;
				break;

			case Reaction.Approaching:
				var flat = (player - WorldPosition).WithZ( 0 );
				if ( flat.Length > ApproachStopDistance )
				{
					if ( nextRepath ) { mover.MoveToPos( player.WithZ( WorldPosition.z ) ); nextRepath = 0.5f; }
				}
				else if ( mover.Moving ) mover.StopMoving( true );
				else mover.TurnToPos( player );
				break;
		}

		// Lost the player for a while: back to wandering.
		if ( reaction != Reaction.None && sinceSeen > 4f )
		{
			reaction = Reaction.None;
			if ( mover.Moving ) mover.StopMoving( false );
			ScriptControlled = HasMainAnimation || (GetComponent<SomaPathfinder>()?.IsMoving ?? false);
		}
	}

	/// <summary>CanInteract: talkable and not already mid-conversation.</summary>
	public bool CanInteract => CanBeTalkedTo && !IsTalking;

	/// <summary>OnInteract: the NPC stops walking so the player can talk to it.</summary>
	public void Interact() => GetComponent<SomaPathfinder>()?.Stop();

	/// <summary>
	/// Sets and plays the main animation. Like the original, a non-empty animation turns off movement animations
	/// and an empty one turns them back on.
	/// </summary>
	public void SetMainAnimation( string anim, float fadeTime = 0.5f )
	{
		anim ??= "";
		if ( MainAnimation == anim ) return;

		MainAnimation = anim;
		var a = Animator;
		if ( a.IsValid() )
		{
			a.UseMovementAnimations = anim == "";
			a.StopExtra();
			a.SetMain( anim == "" ? null : anim );
		}
		ScriptControlled = anim != "" || (GetComponent<SomaPathfinder>()?.IsMoving ?? false);
	}

	/// <summary>Plays a one-shot animation over everything, then returns to the main animation.</summary>
	public void PlayExtraAnimation( string anim, float fadeTime = 0.3f, Action<string, string> done = null )
	{
		var a = Animator;
		if ( !a.IsValid() ) return;
		a.PlayExtra( anim, () => done?.Invoke( GameObject.Name, anim ) );
	}

	/// <summary>Plays a looping or one-shot animation without claiming main-animation status (used by tracks).</summary>
	public void PlayLooseAnimation( string anim, bool loop )
	{
		var a = Animator;
		if ( !a.IsValid() ) return;
		if ( loop ) a.SetMain( anim ); else a.PlayExtra( anim, null );
	}

	public void StopExtraAnimation( float fadeTime = 0f ) => Animator?.StopExtra();

	public void StopAllAnimations( float fadeTime = 0f )
	{
		MainAnimation = "";
		var a = Animator;
		if ( a.IsValid() ) { a.StopExtra(); a.SetMain( null ); }
	}

	public void PlayEmotion( string emotion, float duration, float weight = 1f, float fadeTime = 0.25f )
	{
		Emotion = emotion;
		EmotionWeight = weight;
		emotionEnd = duration;
	}

	/// <summary>MoveToNode: movement animations are on while walking, the main animation resumes on arrival.</summary>
	public void MoveToNode( string node, Action<string, bool> callback )
	{
		var a = Animator;
		if ( a.IsValid() ) a.UseMovementAnimations = true;
		GetComponent<SomaPathfinder>()?.MoveToNode( node, 1.0f, true, null, callback );
	}
}

/// <summary>
/// SOMA rigs don't use the citizen animgraph, so this picks sequences itself.
/// Priority: extra (one-shot) > movement (walk/run/backward) > main (scripted) > idle, with occasional idle extras.
/// Thresholds are the ones Agent_Humanoid.hps sets on its char mover (metres per second).
/// </summary>
public sealed class SomaNpcAnimator : Component
{
	const float M = SomaEntity.Metre;

	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public SomaHeadTracker Head { get; set; }

	[Property] public string IdleSequence { get; set; }
	[Property] public string WalkSequence { get; set; }
	[Property] public string RunSequence { get; set; }
	[Property] public string BackwardSequence { get; set; }

	[Property] public string IdleExtraPrefix { get; set; }
	[Property] public string[] IdleExtraNames { get; set; } = Array.Empty<string>();
	[Property] public float IdleExtraMinWait { get; set; } = 4f;
	[Property] public float IdleExtraMaxWait { get; set; } = 10f;
	[Property] public bool IdleExtraPausesHead { get; set; } = true;

	/// <summary>The entity's per-animation Speed attribute, applied at playback (sign handled when baking).</summary>
	[Property] public string[] SpeedNames { get; set; } = Array.Empty<string>();
	[Property] public float[] SpeedValues { get; set; } = Array.Empty<float>();

	[Property] public float StoppedToWalk { get; set; } = 0.05f * M;
	[Property] public float WalkToStopped { get; set; } = 0.025f * M;
	[Property] public float WalkToRun { get; set; } = 3f * M;
	[Property] public float RunToWalkMul { get; set; } = 0.8f;

	/// <summary>When false (scripted main animation) walking and running no longer swap sequences.</summary>
	[Property] public bool UseMovementAnimations { get; set; } = true;

	/// <summary>HPL3 SetMoveSpeedAnimMul: how much faster the walk clip plays per metre per second (Leviathan 0.35).</summary>
	[Property] public float MoveSpeedAnimMul { get; set; } = 1f;

	/// <summary>Sound events from the .ent: clip name, seconds into the clip, FMOD event.</summary>
	[Property] public string[] EventClips { get; set; } = Array.Empty<string>();
	[Property] public float[] EventTimes { get; set; } = Array.Empty<float>();
	[Property] public string[] EventSounds { get; set; } = Array.Empty<string>();

	string eventClip;
	float eventTime;

	string main;
	bool reported;
	string extra;
	Action extraDone;
	bool extraIsIdle;
	TimeSince sinceExtra;
	TimeUntil nextIdleExtra;
	bool nextIdleExtraSet;

	bool walking, running;
	string current;
	bool currentLoop;

	public void SetMain( string anim ) => main = anim;

	/// <summary>Play the sounds whose time the current clip has just passed.</summary>
	void PlayAnimationEvents()
	{
		if ( current == null || EventClips.Length == 0 || !Renderer.Enabled ) return;

		var duration = Renderer.Sequence.Duration;
		if ( duration <= 0f ) return;

		var now = currentLoop ? Renderer.Sequence.Time % duration : Renderer.Sequence.Time;
		var last = eventClip == current ? eventTime : -1f;
		eventClip = current;
		eventTime = now;

		for ( int i = 0; i < EventClips.Length; i++ )
		{
			if ( !string.Equals( EventClips[i], current, StringComparison.OrdinalIgnoreCase ) ) continue;
			var t = EventTimes[i];
			var passed = now >= last ? t > last && t <= now : t > last || t <= now; // the second case is a loop wrapping
			if ( passed ) SomaAudio.PlayAt( EventSounds[i], WorldPosition, range: 20f );
		}
	}

	public bool HasAnimation( string name ) => !string.IsNullOrEmpty( name ) && Array.IndexOf( SpeedNames, name ) >= 0;

	/// <summary>
	/// Walk and run scale with how fast the character really moves (HPL3's SetMoveSpeedAnimMul), using the entity Speed as the
	/// factor; everything else plays at its own Speed (1 for most clips).
	/// </summary>
	float RateFor( string anim, bool locomotion, float metresPerSecond )
	{
		var i = Array.IndexOf( SpeedNames, anim );
		var factor = i >= 0 && i < SpeedValues.Length && SpeedValues[i] > 0.01f ? SpeedValues[i] : 1f;
		return locomotion ? Math.Clamp( factor * MathF.Max( metresPerSecond, 0.1f ) * MoveSpeedAnimMul, 0.3f, 4f ) : factor;
	}

	public void PlayExtra( string anim, Action done ) => StartExtra( anim, done, false );

	void StartExtra( string anim, Action done, bool idle )
	{
		extra = anim;
		extraDone = done;
		extraIsIdle = idle;
		sinceExtra = 0;
		current = null; // restart even if the same clip is already playing
	}

	public void StopExtra()
	{
		extra = null;
		extraDone = null;
		extraIsIdle = false;
		if ( Head.IsValid() ) Head.Paused = false;
	}

	protected override void OnUpdate()
	{
		if ( !Renderer.IsValid() ) return;
		PlayAnimationEvents();

		var mover = GetComponent<SomaCharMover>();
		var velocity = mover.IsValid() ? mover.CurrentVelocity : Vector3.Zero;
		var speed = velocity.WithZ( 0 ).Length;
		if ( mover.IsValid() && mover.Use3DMovement ) speed = velocity.Length;

		// Hysteresis between stopped, walking and running (HPL3 SetStoppedToWalkSpeed, SetWalkToRunSpeed, ...).
		if ( !walking && speed > StoppedToWalk ) walking = true;
		else if ( walking && speed < WalkToStopped ) walking = false;
		if ( !running && speed > WalkToRun * RunToWalkMul ) running = true;
		else if ( running && speed < WalkToRun * RunToWalkMul * RunToWalkMul ) running = false;

		var locomotion = UseMovementAnimations && walking;
		var hasMain = !string.IsNullOrEmpty( main );

		string want;
		bool loop = true;
		var loco = false;

		if ( extra != null )
		{
			want = extra;
			loop = false;
			var duration = Renderer.Sequence.Duration;
			// The clip's own clock may carry on from the previous clip, so also wait for the clip's real length to pass.
			if ( current == extra && sinceExtra > 0.1f && duration > 0f && Renderer.Sequence.Time >= duration - 0.02f && sinceExtra * Renderer.PlaybackRate >= duration - 0.05f )
			{
				var done = extraDone;
				StopExtra();
				done?.Invoke();
				return;
			}
		}
		else if ( locomotion )
		{
			loco = true;
			var backwards = velocity.Length > 1f && Vector3.Dot( velocity.Normal, WorldRotation.Forward ) < -0.3f;
			want = backwards && !string.IsNullOrEmpty( BackwardSequence ) ? BackwardSequence
				: running && !string.IsNullOrEmpty( RunSequence ) ? RunSequence
				: !string.IsNullOrEmpty( WalkSequence ) ? WalkSequence
				: IdleSequence;
		}
		else if ( hasMain )
		{
			want = main;
		}
		else
		{
			want = IdleSequence;

			// Occasionally play one of the idle_extra clips, but only while genuinely idle.
			if ( IdleExtraNames.Length > 0 )
			{
				if ( !nextIdleExtraSet ) { nextIdleExtra = Game.Random.Float( IdleExtraMinWait, MathF.Max( IdleExtraMinWait, IdleExtraMaxWait ) ); nextIdleExtraSet = true; }
				if ( nextIdleExtra )
				{
					nextIdleExtraSet = false;
					if ( IdleExtraPausesHead && Head.IsValid() ) Head.Paused = true;
					StartExtra( IdleExtraNames[Game.Random.Int( 0, IdleExtraNames.Length - 1 )], null, true );
					return;
				}
			}
		}

		if ( string.IsNullOrEmpty( want ) )
		{
			if ( !reported ) { reported = true; Log.Warning( $"[SOMA] {GameObject.Name}: no idle/walk/run animation configured (model has no matching clips)" ); }
			return;
		}
		Renderer.PlaybackRate = RateFor( want, loco, speed / M );
		if ( want == current && loop == currentLoop ) return;
		if ( !reported ) { reported = true; Log.Info( $"[SOMA] {GameObject.Name}: animator playing '{want}'" ); }
		current = want;
		currentLoop = loop;
		Renderer.Sequence.Name = want;
		Renderer.Sequence.Looping = loop;
		if ( extra != null && want == extra ) Renderer.Sequence.Time = 0f; // play it from its start
	}
}
