using System;
using System.Collections.Generic;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace Soma;

/// <summary>Glob matcher for entity names ('*' and '?'), used by the script helpers.</summary>
static class Wild
{
	public static bool Match( string pattern, string text )
	{
		if ( pattern == null || text == null ) return false;
		int p = 0, t = 0, star = -1, mark = 0;
		while ( t < text.Length )
		{
			if ( p < pattern.Length && (pattern[p] == '?' || char.ToLowerInvariant( pattern[p] ) == char.ToLowerInvariant( text[t] )) ) { p++; t++; }
			else if ( p < pattern.Length && pattern[p] == '*' ) { star = p++; mark = t; }
			else if ( star >= 0 ) { p = star + 1; t = ++mark; }
			else return false;
		}
		while ( p < pattern.Length && pattern[p] == '*' ) p++;
		return p == pattern.Length;
	}
}

/// <summary>Agent state: senses, player detection, static collider, auto-disable. (Agent_* helpers)</summary>
public sealed class SomaAgent : Component
{
	[Property] public float SightRange { get; set; } = 1200f;
	[Property] public float SightFov { get; set; } = 140f;
	[Property] public float DetectionMemory { get; set; } = 5f;
	[Property] public float HearingRange { get; set; } = 250f;

	[Property] public bool SensesActive { get; set; } = true;
	public float SightRangeMul { get; set; } = 1f;
	public bool StaticCollider { get; private set; }
	public bool PlayerDetected { get; private set; }

	/// <summary>True while scripted movement/animation owns the character (stops idle wandering).</summary>
	public bool ScriptControlled { get; set; }

	// Attacker callbacks (instance variables on placed agents).
	public string AttackerTeleportPos { get; set; } = "";
	public string AttackerDamageCallback { get; set; } = "";
	public string AttackerCustomCallback { get; set; } = "";

	bool autoDisable;
	float autoDisableDistance;
	Action<string> autoDisableCallback;
	TimeSince sinceSeen;
	TimeSince sinceDisableCheck;
	TimeUntil nextLook;

	public void SetStaticCollider( bool x )
	{
		StaticCollider = x;
		// "static and NOT move about": stop the nav agent from driving the character.
		var agent = GetComponent<NavMeshAgent>();
		if ( agent.IsValid() ) agent.Enabled = !x;
	}

	public void RevealPlayerPos()
	{
		PlayerDetected = true;
		sinceSeen = 0;
	}

	public void ResetPlayerDetectionState() => PlayerDetected = false;

	public void SetAutoDisable( bool active, float minDistance )
	{
		autoDisable = active;
		autoDisableDistance = minDistance;
	}

	public void SetAutoDisableCallback( Action<string> callback ) => autoDisableCallback = callback;

	protected override void OnUpdate()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var playerPos = camera.WorldPosition;

		if ( SensesActive && nextLook )
		{
			nextLook = 0.1f;
			if ( SomaPerception.For( GameObject ).TryGetTarget( out var player ) && CanSee( player.Eye ) ) { PlayerDetected = true; sinceSeen = 0; }
			else if ( PlayerDetected && sinceSeen > DetectionMemory ) PlayerDetected = false;
		}

		if ( autoDisable && sinceDisableCheck > 0.5f )
		{
			sinceDisableCheck = 0;
			var toAgent = WorldPosition - playerPos;
			var farEnough = toAgent.Length > autoDisableDistance;
			var inView = Vector3.Dot( camera.WorldRotation.Forward, toAgent.Normal ) > 0.2f;
			if ( farEnough && !inView )
			{
				autoDisableCallback?.Invoke( GameObject.Name );
				GameObject.Enabled = false;
			}
		}
	}

	bool CanSee( Vector3 target )
	{
		var eye = WorldPosition + Vector3.Up * 60f;
		var delta = target - eye;
		if ( delta.Length > SightRange * SightRangeMul ) return false;

		if ( delta.Length < HearingRange ) return true; // heard, not seen

		var cos = MathF.Cos( SightFov * 0.5f * MathF.PI / 180f );
		var mover = GetComponent<SomaCharMover>();
		var facing = mover.IsValid() ? mover.FacingRotation : WorldRotation;
		if ( Vector3.Dot( facing.Forward, delta.Normal ) < cos ) return false;

		return SomaPlayers.LineOfSight( Scene, GameObject, eye, target );
	}
}

public enum SomaMoveDirection { Forward, Backward, Left, Right }

/// <summary>Moves and turns the character, and owns its facing. (CharMover_* helpers)</summary>
public sealed class SomaCharMover : Component
{
	[Property] public float[] SpeedStates { get; set; } = { 60f, 160f };
	[Property] public float ArrivalRadius { get; set; } = 20f;

	/// <summary>Speed for ground moves. NavigationLayer overwrites the agent's MaxSpeed, so it's kept here.</summary>
	[Property] public float ForwardSpeed { get; set; } = 60f;

	[Property] public SomaMoveDirection Direction { get; set; } = SomaMoveDirection.Forward;
	[Property] public bool WallAvoidance { get; set; } = true;
	[Property] public bool UseMoveStateAnimations { get; set; } = true;
	/// <summary>Visual child rotated independently so NavMeshAgent root transforms don't invalidate its path.</summary>
	[Property] public GameObject VisualRoot { get; set; }
	public Rotation FacingRotation => !Use3DMovement && VisualRoot.IsValid() ? VisualRoot.WorldRotation : WorldRotation;
	public bool Moving { get; private set; }
	public Vector3 Goal { get; private set; }

	// 3D movement (swimming/flying agents): no NavMesh, straight line with wall avoidance.
	[Property] public bool Use3DMovement { get; set; }
	[Property] public float MaxSpeed3D { get; set; } = 2f * SomaEntity.Metre;
	[Property] public float Acceleration3D { get; set; } = 1f * SomaEntity.Metre;
	[Property] public float BodyRadius { get; set; } = 24f;
	[Property] public float PitchAmount { get; set; } = 0.3f;
	[Property] public bool BankingActive { get; set; }
	[Property] public float BankingAngleMul { get; set; } = 0.3f;
	[Property] public float BankingMaxAngle { get; set; } = 45f * MathF.PI / 180f;
	[Property] public float BankingSpeedMul { get; set; } = 3f;
	[Property] public float BankingMaxSpeed { get; set; } = 1f;
	[Property] public float WallLookAhead { get; set; } = 2.5f * SomaEntity.Metre;
	[Property] public float WallStrength { get; set; } = 8f;

	Vector3 velocity3D;
	float bank;
	float lastYaw;

	/// <summary>Current velocity, from the nav agent or the 3D mover.</summary>
	public Vector3 CurrentVelocity
	{
		get
		{
			if ( Use3DMovement ) return velocity3D;
			var agent = GetComponent<NavMeshAgent>();
			return agent.IsValid() ? agent.Velocity : Vector3.Zero;
		}
	}

	/// <summary>Raised when a move ends. True if the goal was reached.</summary>
	public event Action<bool> Arrived;

	// Turn tuning (radians, as in the original script API).
	[Property] public float TurnMinBreakAngle { get; set; } = 0.5f;
	[Property] public float TurnBreakMul { get; set; } = 0.5f;
	[Property] public float TurnSpeedMul { get; set; } = 4f;
	[Property] public float TurnMaxSpeed { get; set; } = 6f;

	float? turnTargetYaw;
	Action turnedCallback;
	TimeSince sinceMoveStart;

	public void SetSpeedState( int index )
	{
		if ( SpeedStates == null || SpeedStates.Length == 0 ) return;
		SetMaxForwardSpeed( SpeedStates[Math.Clamp( index, 0, SpeedStates.Length - 1 )] );
	}

	public void SetMaxForwardSpeed( float speed )
	{
		if ( Use3DMovement ) { MaxSpeed3D = speed; return; }
		if ( ForwardSpeed == speed ) return;
		ForwardSpeed = speed;

		var agent = GetComponent<NavMeshAgent>();
		if ( agent.IsValid() ) agent.MaxSpeed = speed;
		if ( Moving ) GetComponent<NavigationLayer>()?.MoveTo( Goal, ArrivalRadius, speed, null );
	}

	public void MoveToPos( Vector3 pos )
	{
		Goal = pos;
		if ( Use3DMovement )
		{
			Moving = true;
			sinceMoveStart = 0;
			var agent3 = GetComponent<SomaAgent>();
			if ( agent3.IsValid() ) agent3.ScriptControlled = true;
			return;
		}

		var agent = GetComponent<NavMeshAgent>();
		if ( !agent.IsValid() || !agent.Enabled ) return;

		Moving = true;
		sinceMoveStart = 0;
		// NavigationLayer owns ground movement. In particular, it configures the
		// NavMeshAgent's movement mode and keeps its simulated position in sync.
		// Calling NavMeshAgent.MoveTo directly bypasses the layer's movement state.
		var navigation = GetComponent<NavigationLayer>();
		if ( !navigation.IsValid() )
		{
			Log.Warning( $"[SOMA MOVE] {GameObject.Name}: NavigationLayer is missing; cannot move this ground NPC." );
			Moving = false;
			return;
		}
		agent.UpdateRotation = false; // Facing is handled by this mover's visual-root rotation.
		navigation.MoveTo( pos, ArrivalRadius, ForwardSpeed, null );

		var npc = GetComponent<SomaNpc>();
		if ( npc.IsValid() ) npc.ScriptControlled = true;
	}

	public void StopMoving( bool reached = false )
	{
		if ( !Moving ) return;
		Moving = false;
		if ( !Use3DMovement )
		{
			var navigation = GetComponent<NavigationLayer>();
			if ( navigation.IsValid() ) navigation.Stop();
			else
			{
				var agent = GetComponent<NavMeshAgent>();
				if ( agent.IsValid() ) agent.Stop();
			}
		}
		Arrived?.Invoke( reached );
	}

	public void TurnToPos( Vector3 pos, Action done = null )
	{
		var d = pos - WorldPosition;
		if ( d.WithZ( 0 ).Length < 0.01f ) { done?.Invoke(); return; }
		turnTargetYaw = YawOf( d );
		turnedCallback = done;
	}

	public void TurnInstantlyToPos( Vector3 pos )
	{
		var d = pos - WorldPosition;
		if ( d.WithZ( 0 ).Length < 0.01f ) return;
		turnTargetYaw = null;
		SetFacingRotation( Rotation.FromYaw( YawOf( d ) ) );
	}

	void SetFacingRotation( Rotation rotation )
	{
		if ( !Use3DMovement && VisualRoot.IsValid() ) VisualRoot.WorldRotation = rotation;
		else WorldRotation = rotation;
	}

	public void StopTurning()
	{
		turnTargetYaw = null;
		turnedCallback = null;
	}

	protected override void OnUpdate()
	{
		if ( Use3DMovement ) { Update3D(); return; }

		var agent = GetComponent<NavMeshAgent>();
		var velocity = agent.IsValid() ? agent.Velocity.WithZ( 0 ) : Vector3.Zero;

		// Facing: an explicit turn wins, otherwise face along the direction of travel.
		float? want = turnTargetYaw;
		if ( want == null && velocity.Length > 5f )
			want = YawOf( velocity ) + DirectionOffset();

		if ( want is { } target )
		{
			var current = FacingRotation.Angles().yaw;
			var diff = Wrap180( target - current ) * MathF.PI / 180f;
			var abs = MathF.Abs( diff );

			if ( turnTargetYaw != null && abs < 0.02f )
			{
				SetFacingRotation( Rotation.FromYaw( target ) );
				turnTargetYaw = null;
				var cb = turnedCallback;
				turnedCallback = null;
				cb?.Invoke();
			}
			else
			{
				var speed = MathF.Min( abs * TurnSpeedMul, TurnMaxSpeed );
				var step = MathF.Min( speed * Time.Delta, abs ) * MathF.Sign( diff ) * 180f / MathF.PI;
				SetFacingRotation( Rotation.FromYaw( current + step ) );
			}
		}

		if ( Moving && agent.IsValid() )
		{
			var dist = (Goal - WorldPosition).WithZ( 0 ).Length;
			if ( dist <= ArrivalRadius ) StopMoving( true );
			else if ( sinceMoveStart > 2.0f && !agent.IsNavigating )
			{
				Log.Warning( $"[SOMA] {GameObject.Name}: move cancelled, no path to {Goal} (distance {dist})" );
				StopMoving( dist <= ArrivalRadius * 2f );
			}
		}
	}

	void Update3D()
	{
		var dt = Time.Delta;
		var desired = Vector3.Zero;

		if ( Moving )
		{
			var to = Goal - WorldPosition;
			var dist = to.Length;
			if ( dist <= ArrivalRadius ) StopMoving( true );
			else
			{
				var dir = to / dist;

				// Wall avoidance: steer away from whatever the nose is about to hit.
				var ahead = velocity3D.Length > 1f ? velocity3D.Normal : dir;
				var hit = Scene.Trace.Sphere( BodyRadius, WorldPosition, WorldPosition + ahead * WallLookAhead )
					.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "npc" ).Run();
				if ( hit.Hit && WallAvoidance )
					dir = (dir + hit.Normal * WallStrength * (1f - hit.Fraction)).Normal;

				// Slow down for the last stretch so it doesn't orbit the goal.
				var slow = Math.Clamp( dist / (MaxSpeed3D * 0.5f), 0.2f, 1f );
				desired = dir * MaxSpeed3D * slow;
			}
		}

		velocity3D = Vector3.Lerp( velocity3D, desired, Math.Clamp( Acceleration3D / MathF.Max( 1f, MaxSpeed3D ) * dt, 0f, 1f ) );

		// Move, sliding along anything solid.
		var step = velocity3D * dt;
		if ( step.Length > 0.001f )
		{
			var move = Scene.Trace.Sphere( BodyRadius, WorldPosition, WorldPosition + step )
				.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "npc" ).Run();
			if ( move.Hit )
			{
				velocity3D -= move.Normal * Vector3.Dot( velocity3D, move.Normal );
				WorldPosition = move.EndPosition;
			}
			else WorldPosition += step;
		}

		// Facing: along travel, pitch scaled by PitchAmount, roll from turn rate.
		var yaw = WorldRotation.Angles().yaw;
		if ( velocity3D.WithZ( 0 ).Length > 5f ) yaw = YawOf( velocity3D ) + DirectionOffset();
		var pitch = velocity3D.Length > 5f ? -MathF.Asin( Math.Clamp( velocity3D.z / velocity3D.Length, -1f, 1f ) ) * 180f / MathF.PI * PitchAmount : 0f;

		var yawRate = dt > 0 ? Wrap180( yaw - lastYaw ) * MathF.PI / 180f / dt : 0f;
		lastYaw = yaw;
		if ( BankingActive )
		{
			var targetBank = Math.Clamp( -yawRate * BankingAngleMul, -BankingMaxAngle, BankingMaxAngle );
			var delta = Math.Clamp( (targetBank - bank) * BankingSpeedMul, -BankingMaxSpeed, BankingMaxSpeed ) * dt;
			bank += delta;
		}

		WorldRotation = Rotation.From( pitch, yaw, bank * 180f / MathF.PI );
	}

	float DirectionOffset() => Direction switch
	{
		SomaMoveDirection.Backward => 180f,
		SomaMoveDirection.Left => 90f,
		SomaMoveDirection.Right => -90f,
		_ => 0f
	};

	static float Wrap180( float a )
	{
		a %= 360f;
		return a > 180f ? a - 360f : a < -180f ? a + 360f : a;
	}

	static float YawOf( Vector3 d ) => MathF.Atan2( d.y, d.x ) * 180f / MathF.PI;
}

/// <summary>Goal and track based path following on top of the char mover. (Pathfinder_* helpers)</summary>
public sealed class SomaPathfinder : Component
{
	record TrackNode( string Node, float MinWait, float MaxWait, string Anim, bool LoopAnim );

	public bool IsMoving { get; private set; }

	Action<string, bool> endCallback;
	bool exactStop = true;
	float updateFreq;
	GameObject followTarget;
	Vector3 followOffset;
	Vector3 goal;
	TimeSince sinceRepath;

	readonly List<TrackNode> track = new();
	int trackIndex;
	bool trackActive, trackLoop;
	float trackUpdateFreq;
	Action<string> trackEndCallback;
	float waitUntil = -1f;

	protected override void OnEnabled()
	{
		var mover = GetComponent<SomaCharMover>();
		if ( mover.IsValid() ) mover.Arrived += OnArrived;
	}

	protected override void OnDisabled()
	{
		var mover = GetComponent<SomaCharMover>();
		if ( mover.IsValid() ) mover.Arrived -= OnArrived;
	}

	public bool MoveTo( Vector3 pos, float updateFreq, bool exactStop, Action<bool> result, Action<string, bool> end )
	{
		var mover = GetComponent<SomaCharMover>();
		if ( !mover.IsValid() ) { result?.Invoke( false ); return false; }

		this.updateFreq = updateFreq;
		this.exactStop = exactStop;
		endCallback = end;
		followTarget = null;
		goal = pos;
		IsMoving = true;
		sinceRepath = 0;
		mover.MoveToPos( pos );
		result?.Invoke( true );
		return true;
	}

	public bool MoveToNode( string nodeName, float updateFreq, bool exactStop, Action<bool> result, Action<string, bool> end )
	{
		var node = SomaScript.FindObject( nodeName );
		if ( node == null ) { result?.Invoke( false ); return false; }

		var ok = MoveTo( node.WorldPosition, updateFreq, exactStop, result, end );
		if ( ok ) followTarget = updateFreq > 0 ? node : null;
		return ok;
	}

	public void SetEndCallback( Action<string, bool> end ) => endCallback = end;

	public void Stop()
	{
		IsMoving = false;
		followTarget = null;
		var mover = GetComponent<SomaCharMover>();
		if ( mover.IsValid() ) mover.StopMoving( false );
	}

	// --- Tracks ---

	public void ClearTrack()
	{
		trackActive = false;
		track.Clear();
		trackIndex = 0;
	}

	public void AddTrackNode( string node, float minWait, float maxWait, string anim, bool loopAnim )
		=> track.Add( new TrackNode( node, minWait, maxWait, anim, loopAnim ) );

	public void StartTrack( bool loop, float updateFreq, Action<string> endOfTrack )
	{
		if ( track.Count == 0 ) return;
		trackLoop = loop;
		trackUpdateFreq = updateFreq;
		trackEndCallback = endOfTrack;
		trackIndex = 0;
		trackActive = true;
		GoToTrackNode();
	}

	public void StopTrack()
	{
		trackActive = false;
		waitUntil = -1f;
		Stop();
	}

	void GoToTrackNode()
	{
		var node = track[trackIndex];
		waitUntil = -1f;
		MoveToNode( node.Node, trackUpdateFreq, true, null, null );
	}

	void ReleaseControl()
	{
		var npc = GetComponent<SomaNpc>();
		if ( npc.IsValid() && npc.HasMainAnimation ) return;
		var agent = GetComponent<SomaAgent>();
		if ( agent.IsValid() ) agent.ScriptControlled = false;
	}

	void OnArrived( bool reached )
	{
		if ( !IsMoving ) return;
		IsMoving = false;

		if ( reached && exactStop )
		{
			var agent = GetComponent<NavMeshAgent>();
			if ( agent.IsValid() ) agent.SetAgentPosition( goal );
		}

		endCallback?.Invoke( GameObject.Name, reached );

		if ( trackActive )
		{
			var node = track[trackIndex];
			var npc = GetComponent<SomaNpc>();
			if ( !string.IsNullOrEmpty( node.Anim ) && npc.IsValid() ) npc.PlayLooseAnimation( node.Anim, node.LoopAnim );
			var max = node.MaxWait >= 0 ? node.MaxWait : node.MinWait;
			waitUntil = Time.Now + Game.Random.Float( node.MinWait, MathF.Max( node.MinWait, max ) );
		}
		else
		{
			var npc = GetComponent<SomaNpc>();
			ReleaseControl();
		}
	}

	protected override void OnUpdate()
	{
		// Repath towards a moving goal.
		if ( IsMoving && followTarget.IsValid() && updateFreq > 0 && sinceRepath > 1f / updateFreq )
		{
			sinceRepath = 0;
			goal = followTarget.WorldPosition + followOffset;
			GetComponent<SomaCharMover>()?.MoveToPos( goal );
		}

		// Track: wait at the node, then move on.
		if ( trackActive && !IsMoving && waitUntil >= 0f && Time.Now >= waitUntil )
		{
			trackIndex++;
			if ( trackIndex >= track.Count )
			{
				if ( trackLoop ) trackIndex = 0;
				else
				{
					trackActive = false;
					var cb = trackEndCallback;
					GetComponent<SomaNpc>()?.StopExtraAnimation( 0.2f );
					var npc = GetComponent<SomaNpc>();
					ReleaseControl();
					cb?.Invoke( GameObject.Name );
					return;
				}
			}
			GoToTrackNode();
		}
	}
}

/// <summary>Priority voice playback plus a repeating bark for the current state. (BarkMachine_* helpers)</summary>
public sealed class SomaBarkMachine : Component
{
	public bool BarkActive { get; set; } = true;

	/// <summary>Raised when a voice is accepted: subject, priority.</summary>
	public static event Action<SomaBarkMachine, string, int> VoicePlayed;

	SoundHandle voice;
	int voicePrio;
	SomaBark current;
	TimeUntil nextBark;

	bool Speaking => voice.IsValid() && voice.IsPlaying;
	Vector3 Mouth => WorldPosition + Vector3.Up * 60f;

	/// <summary>Play an FMOD event. A voice already playing is only cut off by a higher priority.</summary>
	public bool PlayVoice( string subject, int prio, float minDistance = -1, float maxDistance = -1, float maxListeningRange = -1 )
	{
		if ( Speaking && prio <= voicePrio ) return false;

		var handle = SomaAudio.PlayAt( subject, Mouth, range: maxDistance > 0 ? maxDistance : 30f, voice: true );
		if ( handle == null ) return false;

		if ( Speaking ) voice.Stop( 0.15f );
		voice = handle;
		voicePrio = prio;
		VoicePlayed?.Invoke( this, subject, prio );
		return true;
	}

	/// <summary>Change what gets barked at random intervals (BarkMachine ChangeState in the scripts).</summary>
	public void SetBark( SomaBark bark )
	{
		if ( current == bark ) return;
		current = bark;
		nextBark = Game.Random.Float( 0.2f, MathF.Max( 0.3f, bark.Min ) );
	}

	public void Silence()
	{
		current = default;
		if ( voice.IsValid() ) voice.Stop( 0.3f );
		voice = null;
	}

	protected override void OnUpdate()
	{
		if ( Speaking ) { voice.Position = Mouth; return; }
		if ( !BarkActive || string.IsNullOrEmpty( current.Event ) || !nextBark ) return;

		// Several events separated by ';' means any one of them.
		var choices = current.Event.Split( ';' );
		PlayVoice( choices[Game.Random.Int( 0, choices.Length - 1 )], 0 );
		nextBark = Game.Random.Float( current.Min, MathF.Max( current.Min, current.Max ) ) + 1f;
	}
}

/// <summary>
/// Turns the neck/head bones towards a target. Configured from the entity's HeadTracker_* variables.
/// Bones are rotated after animation, so it composes with any playing clip.
/// </summary>
public sealed class SomaHeadTracker : Component
{
	[Property] public bool Tracking { get; set; }
	public bool Paused { get; set; }
	public float AngleOffset { get; set; }
	public GameObject Target { get; set; }

	[Property] public string[] BoneNames { get; set; } = Array.Empty<string>();
	[Property] public float[] BoneMuls { get; set; } = Array.Empty<float>();
	[Property] public float SpeedMul { get; set; } = 1f;
	[Property] public float MaxSpeed { get; set; } = 1f;
	[Property] public float MaxAngle { get; set; } = 45f;
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>Yaw/pitch (degrees) of the head relative to the body.</summary>
	public float LookYaw { get; private set; }
	public float LookPitch { get; private set; }

	float yaw, pitch;
	int[] chain;
	List<int>[] subtree;

	protected override void OnUpdate()
	{
		var tx = Target.IsValid() ? Target.WorldPosition : Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : (Vector3?)null;

		float wantYaw = 0, wantPitch = 0;
		if ( Tracking && !Paused && tx is { } t )
		{
			var bodyRotation = Renderer.IsValid() ? Renderer.WorldRotation : WorldRotation;
			var local = bodyRotation.Inverse * (t - (WorldPosition + Vector3.Up * 60f));
			var rawYaw = MathF.Atan2( local.y, local.x ) * 180f / MathF.PI - AngleOffset * 180f / MathF.PI;
			wantYaw = Math.Clamp( rawYaw, -MaxAngle, MaxAngle );
			wantPitch = Math.Clamp( MathF.Atan2( local.z, local.WithZ( 0 ).Length ) * 180f / MathF.PI, -MaxAngle * 0.5f, MaxAngle * 0.5f );
		}

		// Ease towards the target; MaxSpeed is in radians per second as in HPL3.
		var maxStep = MaxSpeed * 180f / MathF.PI * Time.Delta;
		yaw += Math.Clamp( (wantYaw - yaw) * SpeedMul * 4f * Time.Delta, -maxStep, maxStep );
		pitch += Math.Clamp( (wantPitch - pitch) * SpeedMul * 4f * Time.Delta, -maxStep, maxStep );
		LookYaw = yaw;
		LookPitch = pitch;
	}

	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || Renderer.SceneModel is null || BoneNames.Length == 0 ) return;
		if ( MathF.Abs( yaw ) < 0.01f && MathF.Abs( pitch ) < 0.01f ) return;

		if ( chain == null && !Resolve() ) return;

		var scene = Renderer.SceneModel;
		for ( int k = 0; k < chain.Length; k++ )
		{
			if ( chain[k] < 0 ) continue;
			var mul = k < BoneMuls.Length ? BoneMuls[k] : 1f;
			var bodyRotation = Renderer.IsValid() ? Renderer.WorldRotation : WorldRotation;
			var rot = Rotation.FromAxis( Vector3.Up, yaw * mul ) * Rotation.FromAxis( bodyRotation.Right, -pitch * mul );
			var pivot = scene.GetBoneWorldTransform( chain[k] ).Position;

			// Rotating a bone doesn't carry its children in SceneModel, so rotate the whole subtree around the pivot.
			foreach ( var b in subtree[k] )
			{
				var pose = scene.GetBoneWorldTransform( b );
				pose.Position = pivot + rot * (pose.Position - pivot);
				pose.Rotation = rot * pose.Rotation;
				scene.SetBoneWorldTransform( b, pose );
			}
		}
	}

	bool Resolve()
	{
		var bones = Renderer.Model?.Bones;
		if ( bones == null ) return false;

		chain = new int[BoneNames.Length];
		subtree = new List<int>[BoneNames.Length];
		for ( int k = 0; k < BoneNames.Length; k++ )
		{
			var bone = bones.GetBone( BoneNames[k] ) ?? bones.GetBone( BoneNames[k].Replace( " ", "" ) );
			chain[k] = bone?.Index ?? -1;
			subtree[k] = new List<int>();
			if ( bone == null ) continue;

			foreach ( var candidate in bones.AllBones )
				for ( var p = candidate; p != null; p = p.Parent )
					if ( p.Index == bone.Index ) { subtree[k].Add( candidate.Index ); break; }
		}
		return true;
	}
}

/// <summary>Underwater robot: bubble bursts by speed, loop-sound state, pushes loose physics objects. (Agent_SwimBot.hps)</summary>
public sealed class SomaSwimBot : Component
{
	[Property] public float WanderRadius { get; set; } = 600f;
	[Property] public float ForcePushRadius { get; set; } = 70f;
	[Property] public float MinForceSpeed { get; set; } = 0.1f; // m/s
	[Property] public float MaxForceSpeed { get; set; } = 2f;  // m/s
	[Property] public float BubbleSpeedAmount { get; set; } = 1f;
	[Property] public bool BubbleEffectsActive { get; set; }
	[Property] public bool ForceEmitterActive { get; set; }

	public bool SoundsDisabled { get; set; }

	/// <summary>Raised when the original would spawn a bubble burst (no particles are mounted yet).</summary>
	public event Action BubbleBurst;
	/// <summary>Raised when the loop sound should change: -1 none, 0 idle, 1 move.</summary>
	public event Action<int> LoopSoundChanged;

	int bubbleState;
	int loopSound = -1;
	TimeUntil nextWander;

	protected override void OnUpdate()
	{
		var mover = GetComponent<SomaCharMover>();
		if ( !mover.IsValid() ) return;

		var agent = GetComponent<SomaAgent>();
		var scripted = agent.IsValid() && agent.ScriptControlled;
		if ( !scripted && !mover.Moving && nextWander )
		{
			mover.MoveToPos( WorldPosition + Game.Random.VectorInSphere( WanderRadius ) );
			nextWander = Game.Random.Float( 2f, 6f );
		}

		var speed = mover.CurrentVelocity.Length / SomaEntity.Metre; // m/s, as in the script
		UpdateBubbles( speed );
		UpdateLoopSound( speed );
		if ( ForceEmitterActive ) PushThings( speed );
	}

	void UpdateBubbles( float speed )
	{
		if ( !BubbleEffectsActive ) return;
		var a = BubbleSpeedAmount;

		if ( (bubbleState == 0 && speed > 0.1f) || (bubbleState == 1 && speed > 0.3f * a) || (bubbleState == 2 && speed > 0.6f * a) ||
			 (bubbleState == 3 && speed > 0.9f * a) || (bubbleState == 4 && speed > 1.5f * a) || (bubbleState == 5 && speed > 1.9f * a) )
		{
			bubbleState++;
			BubbleBurst?.Invoke();
		}

		if ( (bubbleState == 1 && speed < 0.05f) || (bubbleState == 2 && speed < 0.2f * a) || (bubbleState == 3 && speed < 0.4f * a) ||
			 (bubbleState == 4 && speed < 0.7f * a) || (bubbleState == 5 && speed < 1.2f * a) || (bubbleState == 6 && speed < 1.7f * a) )
		{
			bubbleState--;
			if ( bubbleState <= 1 ) BubbleBurst?.Invoke();
		}
	}

	void UpdateLoopSound( float speed )
	{
		const float minMove = 0.1f;
		var want = SoundsDisabled ? -1 : speed > minMove ? 1 : speed < minMove * 0.75f ? 0 : loopSound;
		if ( want == loopSound ) return;
		loopSound = want;
		LoopSoundChanged?.Invoke( loopSound );
	}

	void PushThings( float speed )
	{
		if ( speed < MinForceSpeed ) return;
		var strength = Math.Clamp( (speed - MinForceSpeed) / MathF.Max( 0.01f, MaxForceSpeed - MinForceSpeed ), 0f, 1f );
		var velocity = GetComponent<SomaCharMover>().CurrentVelocity;

		foreach ( var go in Scene.FindInPhysics( new Sphere( WorldPosition, ForcePushRadius ) ) )
		{
			if ( go == GameObject || go.IsDescendant( GameObject ) ) continue;
			var rb = go.GetComponent<Rigidbody>();
			if ( rb.IsValid() && rb.MotionEnabled ) rb.ApplyImpulse( velocity.Normal * strength * 200f * rb.Mass * Time.Delta );
		}
	}
}

/// <summary>Simple flocking critter: loiters around a group entity and flees. (Critter_* helpers)</summary>
public sealed class SomaCritter : Component
{
	[Property] public float Speed { get; set; } = 40f;
	[Property] public float GroupRadius { get; set; } = 150f;
	[Property] public float EscapeDistance { get; set; } = 160f;

	public GameObject Group { get; set; }
	public List<GameObject> ExtraEscapeEntities { get; } = new();

	Vector3 goal;
	TimeUntil nextGoal;

	protected override void OnUpdate()
	{
		var origin = Group.IsValid() ? Group.WorldPosition : WorldPosition;

		var flee = Vector3.Zero;
		var camera = Scene.Camera;
		if ( camera.IsValid() ) flee += Away( camera.WorldPosition );
		foreach ( var e in ExtraEscapeEntities )
			if ( e.IsValid() ) flee += Away( e.WorldPosition );

		Vector3 move;
		if ( flee.Length > 0.01f ) move = flee.Normal * Speed * 2f;
		else
		{
			if ( nextGoal )
			{
				goal = origin + Game.Random.VectorInSphere( GroupRadius );
				nextGoal = Game.Random.Float( 1.5f, 4f );
			}
			move = (goal - WorldPosition).Normal * Speed;
		}

		if ( move.Length > 0.01f )
		{
			WorldPosition += move * Time.Delta;
			WorldRotation = Rotation.LookAt( move.Normal );
		}
	}

	Vector3 Away( Vector3 from )
	{
		var d = WorldPosition - from;
		var len = d.Length;
		return len < EscapeDistance && len > 0.01f ? d / len * (1f - len / EscapeDistance) : Vector3.Zero;
	}
}
