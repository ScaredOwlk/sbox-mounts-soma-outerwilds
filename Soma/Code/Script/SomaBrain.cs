using System;

namespace Soma;

/// <summary>
/// What the creatures with their own brains have in common: senses, being looked at, moving, teleporting, hiding,
/// attacking, voice and music. Each creature's states live in its own class, ported from its agent script.
/// </summary>
public abstract class SomaBrain : Component
{
	protected const float M = SomaEntity.Metre;

	[Property] public float WalkSpeedMul { get; set; } = 1f;
	[Property] public float RunSpeedMul { get; set; } = 1f;

	/// <summary>Health removed per hit (the script's attack meter damage, out of 100).</summary>
	[Property] public float AttackDamage { get; set; } = 45f;
	[Property] public float AttackDistance { get; set; } = 1.8f * M;
	[Property] public float AttackHitDelay { get; set; } = 0.4f;

	/// <summary>After hitting a player it can't attack again for this long, which is the chance to get away.</summary>
	[Property] public float RecoverTime { get; set; } = 6f;

	/// <summary>Speed states in units per second, in the order of the creature's script.</summary>
	public abstract float[] Speeds { get; }

	/// <summary>Walk to run and run to walk thresholds in metres per second, for the animator.</summary>
	public abstract (float WalkToRun, float RunToWalk) Gait { get; }

	protected abstract string SoundSetName { get; }

	/// <summary>How far footsteps, running, landings and gunfire carry to it, in metres.</summary>
	protected abstract (float Walk, float Run, float Land, float Gunshot) Ears { get; }

	protected SomaCharMover mover;
	protected SomaAgent agent;
	protected SomaNpcAnimator animator;
	protected SomaHeadTracker head;
	protected SomaVoice voice;
	internal SomaSoundSet sounds;
	SomaNpc npc;

	protected SomaTarget target;
	protected bool hasTarget;

	/// <summary>To the target, in metres.</summary>
	protected float distance;

	/// <summary>The target's speed on the scale the scripts use: 0.9 crouched, 2 walking, 4 sprinting.</summary>
	protected float playerSpeed;

	/// <summary>The target's health, 0 to 1.</summary>
	protected float playerHealth;

	/// <summary>The creature can see (or has just been told) where its target is.</summary>
	protected bool detected;

	/// <summary>A player is looking at it.</summary>
	protected bool watched;

	protected Vector3 lastKnown;
	protected Vector3 home;
	protected int knockdowns;
	protected TimeSince sinceKnockdown = 9999f;
	protected TimeUntil recovered;
	protected TimeSince sinceState;
	TimeSince sinceSpoke = 100f;
	TimeUntil alerted;
	TimeUntil attackReady;
	TimeUntil swingHit;
	TimeUntil nextPath;
	TimeUntil nextLook;
	float unwatchedFor = 10f;
	bool swinging;
	bool started;
	bool ambient;

	/// <summary>Enter the first state.</summary>
	protected abstract void Begin();
	protected abstract void Think( float delta );
	protected abstract void Heard( Vector3 position, int priority );
	protected abstract void Provoked();

	/// <summary>The music this creature wants right now. A null track means none.</summary>
	protected abstract (string Track, float Volume, int Priority) Music();

	/// <summary>A hit landed. <paramref name="fatal"/> if it killed.</summary>
	protected abstract void Hit( bool fatal );

	protected virtual float EarMultiplier => 1f;
	protected virtual string[] AttackClips => ["attack", "grab"];

	/// <summary>Stop anything that would outlive the creature, such as looping sounds.</summary>
	protected virtual void Silence() { }

	protected override void OnStart()
	{
		mover = GetComponent<SomaCharMover>();
		agent = GetComponent<SomaAgent>();
		animator = GetComponent<SomaNpcAnimator>();
		head = GetComponent<SomaHeadTracker>();
		voice = GetComponent<SomaVoice>();
		npc = GetComponent<SomaNpc>();
		sounds = SomaSoundSet.For( SoundSetName );

		if ( !mover.IsValid() || !agent.IsValid() || !animator.IsValid() || !npc.IsValid() || !voice.IsValid() )
		{
			Log.Warning( $"[SOMA] {GameObject.Name}: {GetType().Name} is missing components, disabled." );
			Enabled = false;
			return;
		}

		home = WorldPosition;
		mover.SpeedStates = Speeds;
		agent.DetectionMemory = 1f;
		Log.Info( $"[SOMA] {GameObject.Name}: {GetType().Name} started, {npc.Health} health" );
	}

	protected override void OnDisabled() => Silence();
	protected override void OnDestroy() => Silence();

	protected override void OnUpdate()
	{
		if ( IsProxy || !Networking.IsHost ) return;

		// Killed: BaseNpc removes itself and leaves this object as the ragdoll.
		if ( !npc.IsValid() ) { Die(); return; }

		UpdateTarget();
		UpdateWatched();

		if ( !started ) { started = true; Begin(); }

		UpdateNoise();
		Think( Time.Delta );

		var music = Music();
		voice.Music( CameraDistance < 40f ? music.Track : null, music.Volume, music.Priority );
	}

	void UpdateTarget()
	{
		hasTarget = SomaPerception.For( GameObject ).TryGetTarget( out target );
		if ( !hasTarget )
		{
			target = new SomaTarget { Feet = home, Eye = home };
			distance = 999f;
			playerSpeed = 0f;
			playerHealth = 1f;
			detected = false;
			return;
		}

		distance = (target.Feet - WorldPosition).Length / M;
		playerSpeed = SpeedOf( target );
		var health = target.Object.GetComponent<Component.IDamageable>();
		playerHealth = health != null && health.MaxHealth > 0f ? health.Health / health.MaxHealth : 1f;
		detected = agent.PlayerDetected;
		if ( detected ) lastKnown = target.Feet;
	}

	static float SpeedOf( SomaTarget t )
	{
		var speed = t.Velocity.WithZ( 0 ).Length;
		if ( speed < 10f ) return 0f;
		if ( !t.Controller.IsValid() ) return speed / M;

		var walk = t.Controller.WalkSpeed;
		var run = MathF.Max( t.Controller.RunSpeed, walk + 1f );
		if ( t.Controller.IsDucking || speed <= t.Controller.DuckedSpeed * 1.1f ) return 0.9f;
		return speed <= walk ? 2f * speed / walk : 2f + 2f * Math.Clamp( (speed - walk) / (run - walk), 0f, 1f );
	}

	// ---- Being looked at ---------------------------------------------------------------------------------------

	/// <summary>Is any player looking at this point, with nothing solid in the way.</summary>
	protected bool Seen( Vector3 point )
	{
		var players = false;
		foreach ( var go in SomaSenses.Targets )
		{
			if ( !go.IsValid() ) continue;
			var player = go.GetComponent<PlayerController>();
			if ( !player.IsValid() ) continue;
			players = true;

			var eye = go.WorldPosition + Vector3.Up * (player.IsDucking ? 36f : 64f);
			if ( LookingAt( eye, player.EyeAngles.ToRotation().Forward, point ) ) return true;
		}

		var camera = Scene.Camera;
		return !players && camera.IsValid() && LookingAt( camera.WorldPosition, camera.WorldRotation.Forward, point );
	}

	bool LookingAt( Vector3 eye, Vector3 forward, Vector3 point ) =>
		Vector3.Dot( forward, (point - eye).Normal ) > 0.6f && SomaPlayers.LineOfSight( Scene, GameObject, eye, point );

	/// <summary>A glance away has to last a moment before it counts.</summary>
	void UpdateWatched()
	{
		if ( !nextLook ) return;
		nextLook = 0.15f;

		if ( !Hidden && Seen( WorldPosition + Vector3.Up * 50f ) ) unwatchedFor = 0f;
		else unwatchedFor += 0.15f;
		watched = unwatchedFor < 0.6f;
	}

	protected float CameraDistance => Scene.Camera.IsValid() ? (Scene.Camera.WorldPosition - WorldPosition).Length / M : 999f;

	// ---- Hearing and being hurt ---------------------------------------------------------------------------------

	void UpdateNoise()
	{
		if ( !agent.SensesActive ) return;

		var ears = Ears;
		var mul = EarMultiplier;
		if ( !SomaPerception.For( GameObject ).Listen( ears.Walk * mul, ears.Run * mul, ears.Land * mul, ears.Gunshot, out var noise ) ) return;
		if ( !recovered ) return;

		var priority = noise.Kind switch { SomaNoiseKind.Walk => 1, SomaNoiseKind.Run => 3, SomaNoiseKind.Land => 3, _ => 5 };
		Heard( noise.Position, priority );
	}

	/// <summary>Shooting or hitting it sets it on whoever did it.</summary>
	public void OnAttacked( GameObject attacker )
	{
		if ( !Enabled || !mover.IsValid() || !attacker.IsValid() ) return;

		var senses = SomaPerception.For( GameObject );
		senses.ReportAttack( attacker );
		UpdateTarget();
		agent.RevealPlayerPos();
		detected = true;
		lastKnown = attacker.WorldPosition;
		recovered = 0f;
		if ( started ) Provoked();
	}

	// ---- Moving -------------------------------------------------------------------------------------------------

	protected void Speed( int state ) => mover.SetSpeedState( state );

	protected void Go( Vector3 position ) => mover.MoveToPos( position );

	/// <summary>Keep heading for something that moves, without asking for a new path every frame.</summary>
	protected void Chase( Vector3 position )
	{
		if ( !nextPath ) return;
		nextPath = 0.25f;
		mover.MoveToPos( position );
	}

	protected void Stop()
	{
		if ( mover.Moving ) mover.StopMoving( false );
	}

	protected void Face( Vector3 position ) => mover.TurnToPos( position );

	protected float FlatDistance( Vector3 position ) => (position - WorldPosition).WithZ( 0 ).Length / M;

	/// <summary>Degrees between the way it faces and the target.</summary>
	protected float AngleTo( Vector3 position )
	{
		var dot = Vector3.Dot( mover.FacingRotation.Forward, (position - WorldPosition).WithZ( 0 ).Normal );
		return MathF.Acos( Math.Clamp( dot, -1f, 1f ) ) * 180f / MathF.PI;
	}

	/// <summary>A random spot on the navmesh in a ring around a point. Distances in metres.</summary>
	protected bool RandomPoint( Vector3 centre, float min, float max, out Vector3 point )
	{
		for ( var i = 0; i < 6; i++ )
		{
			var angle = Game.Random.Float( 0f, MathF.PI * 2f );
			var radius = Game.Random.Float( min, max ) * M;
			var hit = Scene.NavMesh.GetClosestPoint( centre + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * radius, 150f );
			if ( hit is not { } found || (found - centre).Length < min * M * 0.7f ) continue;
			point = found;
			return true;
		}

		point = centre;
		return false;
	}

	/// <summary>Jump part of the way (0 to 1) along the path to somewhere. Never lands right on top of the target.</summary>
	protected bool Teleport( Vector3 goal, float fraction )
	{
		var path = Scene.NavMesh.CalculatePath( new() { Start = WorldPosition, Target = goal } );
		if ( !path.IsValid ) return false;

		var points = path.Points.Select( p => p.Position ).ToArray();
		if ( points.Length < 2 ) return false;

		var total = 0f;
		for ( var i = 1; i < points.Length; i++ ) total += (points[i] - points[i - 1]).Length;

		var wanted = total * Math.Clamp( fraction, 0f, 1f );
		if ( hasTarget && (goal - target.Feet).Length < 2f * M ) wanted = MathF.Min( wanted, total - 2.2f * M );
		if ( wanted < M ) return false;

		var spot = points[^1];
		for ( var i = 1; i < points.Length; i++ )
		{
			var length = (points[i] - points[i - 1]).Length;
			if ( wanted <= length && length > 0f ) { spot = points[i - 1] + (points[i] - points[i - 1]) * (wanted / length); break; }
			wanted -= length;
		}

		var wasWatched = watched;
		Relocate( spot );
		if ( wasWatched || Seen( spot + Vector3.Up * 50f ) ) SomaAudio.Play2D( "Player/UI/time_glitch", 0.7f );
		return true;
	}

	/// <summary>Put it somewhere else at once, facing its target.</summary>
	protected void Relocate( Vector3 position )
	{
		var moving = mover.Moving;
		var goal = mover.Goal;
		Stop();

		var nav = GetComponent<NavMeshAgent>();
		if ( nav.IsValid() ) nav.SetAgentPosition( position );
		WorldPosition = position;
		if ( hasTarget ) mover.TurnInstantlyToPos( target.Feet );
		if ( moving ) Go( goal );
	}

	protected bool Hidden { get; private set; }

	/// <summary>Gone: not drawn and nothing to shoot.</summary>
	protected void Hide( bool hidden )
	{
		Hidden = hidden;
		if ( animator.IsValid() && animator.Renderer.IsValid() ) animator.Renderer.Enabled = !hidden;
		foreach ( var child in GameObject.Children )
			if ( child.Name == "collider" ) child.Enabled = !hidden;
	}

	// ---- Attacking ----------------------------------------------------------------------------------------------

	/// <summary>Swing if the target is in reach. True while busy attacking, when the state shouldn't move it.</summary>
	protected bool Attack()
	{
		if ( swinging )
		{
			Face( target.Feet );
			if ( swingHit ) FinishSwing();
			return true;
		}

		if ( !hasTarget || !attackReady || !recovered || !InReach( 1f ) ) return false;
		if ( !SomaPlayers.LineOfSight( Scene, GameObject, WorldPosition + Vector3.Up * 50f, target.Eye ) ) return false;

		swinging = true;
		swingHit = AttackHitDelay;
		Stop();
		Face( target.Feet );
		PlayClip( AttackClips );
		return true;
	}

	bool InReach( float slack ) =>
		(target.Feet - WorldPosition).WithZ( 0 ).Length <= AttackDistance * slack && MathF.Abs( target.Feet.z - WorldPosition.z ) < 72f;

	void FinishSwing()
	{
		swinging = false;
		attackReady = 1.5f;

		// Stepping back during the wind up dodges it.
		if ( !InReach( 1.3f ) || !SomaPlayers.Damage( target, GameObject, AttackDamage ) ) return;

		Log.Info( $"[SOMA] {GameObject.Name}: hit {target.Object.Name} for {AttackDamage}" );
		if ( !target.Controller.IsValid() ) return; // keep at an NPC until it drops

		recovered = RecoverTime;
		knockdowns++;
		sinceKnockdown = 0f;
		Hit( SomaPlayers.IsDead( target ) );
	}

	/// <summary>Play the first clip the entity has that contains one of these names.</summary>
	protected bool PlayClip( params string[] names )
	{
		foreach ( var name in names )
		{
			var clip = animator.SpeedNames.FirstOrDefault( n => n.Contains( name, StringComparison.OrdinalIgnoreCase ) );
			if ( clip == null ) continue;
			animator.PlayExtra( clip, null );
			return true;
		}
		return false;
	}

	// ---- States, voice and music ---------------------------------------------------------------------------------

	/// <summary>Common work for a change of state.</summary>
	protected void Changed( object from, object to )
	{
		sinceState = 0f;
		swinging = false;
		mover.StopTurning();
		animator.StopExtra();
		if ( !from.Equals( to ) ) Log.Info( $"[SOMA] {GameObject.Name}: {from} -> {to}" );
	}

	protected void Senses( float fov, float sightMul )
	{
		agent.SightFov = MathF.Min( fov, 360f );
		agent.SightRangeMul = sightMul;
	}

	internal void Bark( SomaBark bark ) => voice.Bark( bark );

	/// <summary>A one off line, unless it spoke less than <paramref name="quietFor"/> seconds ago.</summary>
	protected void Say( string line, int priority, float quietFor = 0f )
	{
		if ( sinceSpoke <= quietFor ) return;
		sinceSpoke = 0f;
		voice.Say( line, priority );
	}

	/// <summary>Keep the alert music going for a while.</summary>
	protected void Alarm() => alerted = 10f;

	protected bool Alarmed => !alerted;

	/// <summary>
	/// The scripts' ambient music rule: it starts when the creature is noticed or close, and lasts until it is well
	/// away and unseen.
	/// </summary>
	protected bool Ambience( bool calm, float calmNear, float near, float drop )
	{
		var away = CameraDistance;
		if ( ambient ) ambient = detected || watched || away <= drop;
		else ambient = (detected && away < drop) || watched || (!calm && away < near) || away < calmNear;
		return ambient;
	}

	void Die()
	{
		Silence();
		Hide( false );
		if ( animator.IsValid() ) animator.Enabled = false;
		if ( head.IsValid() ) head.Enabled = false;
		if ( agent.IsValid() ) agent.Enabled = false;
		Enabled = false;
	}
}
