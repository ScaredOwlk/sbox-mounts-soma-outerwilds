using System;

namespace Soma;

/// <summary>
/// C# port of SOMA's script/helpers/helper_ai.hps. Function names and argument order match the original
/// so map scripts translate one to one. Callbacks that were function names in AngelScript are delegates here.
/// Entity names support the same '*' and '?' wildcards.
/// </summary>
public static class SomaScript
{
	// --------------------------------------------------------------- lookup

	static Scene Scene => Game.ActiveScene;

	internal static GameObject FindObject( string name )
		=> Scene?.GetAllObjects( true ).FirstOrDefault( o => o.Name == name );

	static IEnumerable<T> All<T>( string name, string caller, string what ) where T : Component
	{
		var found = Scene?.GetAllComponents<T>().Where( c => Wild.Match( name, c.GameObject.Name ) ).ToList() ?? new();
		if ( found.Count == 0 ) Log.Warning( $"[SOMA] Couldn't find {what} '{name}' for {caller}" );
		return found;
	}

	static T One<T>( string name, string caller, string what ) where T : Component
		=> All<T>( name, caller, what ).FirstOrDefault();

	// ================================================================ AGENT BASIC

	/// <summary>Set if the agent will collide with the environment. True makes it static and not move about.</summary>
	public static void Agent_SetStaticCollider( string asAgentName, bool abX )
	{
		foreach ( var a in All<SomaAgent>( asAgentName, nameof( Agent_SetStaticCollider ), "agent" ) ) a.SetStaticCollider( abX );
	}

	/// <summary>Set if the agent has its senses (hearing/vision) enabled.</summary>
	public static void Agent_SetSensesActive( string asAgentName, bool abX )
	{
		foreach ( var a in All<SomaAgent>( asAgentName, nameof( Agent_SetSensesActive ), "agent" ) ) a.SensesActive = abX;
	}

	/// <summary>Reveals the player's current position to the agent.</summary>
	public static void Agent_RevealPlayerPosition( string asAgentName, bool bForceRedetect = false )
	{
		foreach ( var a in All<SomaAgent>( asAgentName, nameof( Agent_RevealPlayerPosition ), "agent" ) )
		{
			if ( bForceRedetect ) a.ResetPlayerDetectionState();
			a.RevealPlayerPos();
		}
	}

	/// <summary>Sets the view range multiplier of the agent.</summary>
	public static void Agent_SetViewRangeMul( string asAgentName, float afRangeMul )
	{
		foreach ( var a in All<SomaAgent>( asAgentName, nameof( Agent_SetViewRangeMul ), "agent" ) ) a.SightRangeMul = afRangeMul;
	}

	/// <summary>Instantly sets the yaw of the agent to look at the target entity.</summary>
	public static void Agent_FaceEntity( string asAgentName, string asLookAtTarget )
	{
		var agents = All<SomaAgent>( asAgentName, nameof( Agent_FaceEntity ), "agent" ).ToList();
		if ( agents.Count == 0 ) return;

		var target = FindObject( asLookAtTarget );
		if ( target == null )
		{
			Log.Warning( $"[SOMA] Couldn't find entity '{asLookAtTarget}' for '{asAgentName}' to be rotated towards in {nameof( Agent_FaceEntity )}" );
			return;
		}

		foreach ( var a in agents )
		{
			var d = (target.WorldPosition - a.WorldPosition).WithZ( 0 );
			if ( d.Length > 0.01f ) a.WorldRotation = Rotation.LookAt( d.Normal );
		}
	}

	/// <summary>Teleport the agent's feet to another entity.</summary>
	public static void Agent_TeleportFeetToEntity( string asAgentName, string asTargetName )
	{
		var agent = One<SomaAgent>( asAgentName, nameof( Agent_TeleportFeetToEntity ), "agent" );
		if ( agent == null ) return;

		var target = FindObject( asTargetName );
		if ( target == null )
		{
			Log.Warning( $"[SOMA] Could not find target entity {asTargetName} for {nameof( Agent_TeleportFeetToEntity )}" );
			return;
		}

		agent.WorldPosition = target.WorldPosition;
		var nav = agent.GetComponent<NavMeshAgent>();
		if ( nav.IsValid() ) nav.SetAgentPosition( target.WorldPosition );
	}

	/// <summary>Disables the agent when far from the player and out of sight.</summary>
	public static void Agent_SetAutoDisableWhenOutOfSightActive( string asAgentName, bool abActive, float afMinDistance )
	{
		foreach ( var a in All<SomaAgent>( asAgentName, nameof( Agent_SetAutoDisableWhenOutOfSightActive ), "agent" ) )
			a.SetAutoDisable( abActive, afMinDistance );
	}

	/// <summary>Callback for the disabling made by Agent_SetAutoDisableWhenOutOfSightActive. Argument is the entity name.</summary>
	public static void Agent_SetAutoDisableCallback( string asAgentName, Action<string> asCallbackFunc )
	{
		foreach ( var a in All<SomaAgent>( asAgentName, nameof( Agent_SetAutoDisableCallback ), "agent" ) )
			a.SetAutoDisableCallback( asCallbackFunc );
	}

	/// <summary>Checks if the agent has detected the player.</summary>
	public static bool Agent_PlayerDetected( string asAgentName )
		=> One<SomaAgent>( asAgentName, nameof( Agent_PlayerDetected ), "agent" )?.PlayerDetected ?? false;

	// ================================================================ CHAR MOVER

	static SomaCharMover Mover( string name, string caller )
	{
		var m = Scene?.GetAllComponents<SomaCharMover>().FirstOrDefault( c => c.GameObject.Name == name );
		if ( m == null ) Log.Warning( $"[SOMA] Could not find char mover in entity '{name}' for {caller}" );
		return m;
	}

	/// <summary>Sets the direction a character faces when walking.</summary>
	public static void CharMover_SetDirection( string asEntityName, SomaMoveDirection aDir )
	{
		if ( Mover( asEntityName, nameof( CharMover_SetDirection ) ) is { } m ) m.Direction = aDir;
	}

	/// <summary>Turns the character towards an entity. Callback fires when it has turned.</summary>
	public static void CharMover_TurnToEntity( string asEntityName, string asTurnToEntityName, Action<string> asTurnedToGoalCallbackFunc = null )
	{
		var m = Mover( asEntityName, nameof( CharMover_TurnToEntity ) );
		if ( m == null ) return;
		var target = FindObject( asTurnToEntityName );
		if ( target == null ) { Log.Warning( $"[SOMA] Could not find turn to entity '{asTurnToEntityName}' for {nameof( CharMover_TurnToEntity )}" ); return; }

		m.TurnToPos( target.WorldPosition, () => asTurnedToGoalCallbackFunc?.Invoke( asEntityName ) );
	}

	/// <summary>Turns the character directly (no easing) to an entity.</summary>
	public static void CharMover_TurnInstantlyToEntity( string asEntityName, string asTurnToEntityName )
	{
		var m = Mover( asEntityName, nameof( CharMover_TurnInstantlyToEntity ) );
		if ( m == null ) return;
		var target = FindObject( asTurnToEntityName );
		if ( target == null ) { Log.Warning( $"[SOMA] Could not find turn to entity '{asTurnToEntityName}' for {nameof( CharMover_TurnInstantlyToEntity )}" ); return; }

		m.TurnInstantlyToPos( target.WorldPosition );
	}

	/// <summary>Moves the character to an entity (feet position), with an optional offset.</summary>
	public static void CharMover_MoveToEntity( string asEntityName, string asMoveToEntityName, Vector3 avOffset = default )
	{
		var m = Mover( asEntityName, nameof( CharMover_MoveToEntity ) );
		if ( m == null ) return;
		var target = FindObject( asMoveToEntityName );
		if ( target == null ) { Log.Warning( $"[SOMA] Could not find move to entity '{asMoveToEntityName}' for {nameof( CharMover_MoveToEntity )}" ); return; }

		m.MoveToPos( target.WorldPosition + avOffset );
	}

	/// <summary>Moves the character to a position (feet position).</summary>
	public static void CharMover_MoveToPos( string asEntityName, Vector3 avPosition )
	{
		if ( Mover( asEntityName, nameof( CharMover_MoveToPos ) ) is { } m ) m.MoveToPos( avPosition );
	}

	/// <summary>Sets the speed state of the character (index into SpeedStates; 0 = walk, 1 = run by default).</summary>
	public static void CharMover_SetSpeedState( string asEntityName, int alIndex )
	{
		if ( Mover( asEntityName, nameof( CharMover_SetSpeedState ) ) is { } m ) m.SetSpeedState( alIndex );
	}

	/// <summary>If the char mover should change animations based on movement.</summary>
	public static void CharMover_SetUseMoveStateAnimations( string asEntityName, bool abX )
	{
		var m = Mover( asEntityName, nameof( CharMover_SetUseMoveStateAnimations ) );
		if ( m == null ) return;
		m.UseMoveStateAnimations = abX;
		var animator = m.GetComponent<SomaNpcAnimator>();
		if ( animator.IsValid() ) animator.UseMovementAnimations = abX;
	}

	/// <summary>Plays an animation through the char mover.</summary>
	public static void CharMover_PlayAnimation( string asEntityName, string asAnimName, float afFadeTime = 0.3f,
		bool abLoop = false, bool abPlayTransition = true, Action<string, string> asCallback = null )
	{
		var m = Mover( asEntityName, nameof( CharMover_PlayAnimation ) );
		if ( m == null ) return;
		var npc = m.GetComponent<SomaNpc>();
		if ( !npc.IsValid() ) return;

		if ( abLoop ) npc.SetMainAnimation( asAnimName, afFadeTime );
		else npc.PlayExtraAnimation( asAnimName, afFadeTime, asCallback );
	}

	/// <summary>Stops any turning in the char mover.</summary>
	public static void CharMover_StopTurning( string asEntityName )
	{
		if ( Mover( asEntityName, nameof( CharMover_StopTurning ) ) is { } m ) m.StopTurning();
	}

	/// <summary>Sets turning behaviour. Angles in degrees as in the original.</summary>
	public static void CharMover_SetTurnRate( string asEntityName, float afMinBreakAngle, float afBreakAngleMul, float afTurnSpeedMul, float afTurnSpeedMax )
	{
		var m = Mover( asEntityName, nameof( CharMover_SetTurnRate ) );
		if ( m == null ) return;
		m.TurnMinBreakAngle = afMinBreakAngle * MathF.PI / 180f;
		m.TurnBreakMul = afBreakAngleMul;
		m.TurnSpeedMul = afTurnSpeedMul;
		m.TurnMaxSpeed = afTurnSpeedMax;
	}

	/// <summary>Sets the max forward speed of the char mover.</summary>
	public static void CharMover_SetMaxForwardSpeed( string asEntityName, float afMaxSpeed )
	{
		if ( Mover( asEntityName, nameof( CharMover_SetMaxForwardSpeed ) ) is { } m ) m.SetMaxForwardSpeed( afMaxSpeed );
	}

	/// <summary>Enables or disables wall avoidance. Stored only; the NavMeshAgent already avoids walls.</summary>
	public static void CharMover_SetWallAvoidanceActive( string asEntityName, bool abX )
	{
		if ( Mover( asEntityName, nameof( CharMover_SetWallAvoidanceActive ) ) is { } m ) m.WallAvoidance = abX;
	}

	// ================================================================ PATHFINDER

	static SomaPathfinder Finder( string name, string caller )
	{
		var p = Scene?.GetAllComponents<SomaPathfinder>().FirstOrDefault( c => c.GameObject.Name == name );
		if ( p == null ) Log.Warning( $"[SOMA] Could not find pathfinder in entity '{name}' for {caller}" );
		return p;
	}

	/// <summary>Moves an entity with a pathfinder to a position. Callback gets (entityName, reachedEnd).</summary>
	public static void Pathfinder_MoveTo( string asEntityName, Vector3 avPos, Action<string, bool> asCallbackFunc,
		float afUpdateFreq = 0, bool abExactStopAtEnd = true, Action<bool> asResultCallbackFunc = null )
	{
		Finder( asEntityName, nameof( Pathfinder_MoveTo ) )?.MoveTo( avPos, afUpdateFreq, abExactStopAtEnd, asResultCallbackFunc, asCallbackFunc );
	}

	/// <summary>Moves an entity with a pathfinder to a node.</summary>
	public static void Pathfinder_MoveToNode( string asEntityName, string asNodeName, Action<string, bool> asCallbackFunc = null,
		float afUpdateFreq = 0, bool abExactStopAtEnd = true, Action<bool> asResultCallbackFunc = null )
	{
		var p = Finder( asEntityName, nameof( Pathfinder_MoveToNode ) );
		if ( p == null ) return;
		if ( !p.MoveToNode( asNodeName, afUpdateFreq, abExactStopAtEnd, asResultCallbackFunc, asCallbackFunc ) )
			Log.Warning( $"[SOMA] Could not find node '{asNodeName}' for {nameof( Pathfinder_MoveToNode )}" );
	}

	/// <summary>Moves an entity with a pathfinder to another entity.</summary>
	public static void Pathfinder_MoveToEntity( string asPathfinderName, string asEntityName, Action<string, bool> asCallbackFunc,
		float afUpdateFreq = 0, bool abExactStopAtEnd = true, Vector3 avGoalPosOffset = default, Action<bool> asResultCallbackFunc = null )
	{
		var entity = FindObject( asEntityName );
		if ( entity == null ) { Log.Warning( $"[SOMA] Could not find entity '{asEntityName}' to be used as goal in {nameof( Pathfinder_MoveToEntity )}" ); return; }

		Pathfinder_MoveTo( asPathfinderName, entity.WorldPosition + avGoalPosOffset, asCallbackFunc, afUpdateFreq, abExactStopAtEnd, asResultCallbackFunc );
	}

	/// <summary>Stops any movement.</summary>
	public static void Pathfinder_Stop( string asEntityName )
		=> Finder( asEntityName, nameof( Pathfinder_Stop ) )?.Stop();

	/// <summary>Sets the callback for when the pathfinder has reached its goal.</summary>
	public static void Pathfinder_SetEndCallback( string asEntityName, Action<string, bool> asCallbackFunc )
		=> Finder( asEntityName, nameof( Pathfinder_SetEndCallback ) )?.SetEndCallback( asCallbackFunc );

	/// <summary>Checks if the pathfinder is currently moving.</summary>
	public static bool Pathfinder_IsMoving( string asEntityName )
		=> Finder( asEntityName, nameof( Pathfinder_IsMoving ) )?.IsMoving ?? false;

	/// <summary>Clears all track nodes and stops the track.</summary>
	public static void Pathfinder_Track_Clear( string asEntityName )
		=> Finder( asEntityName, nameof( Pathfinder_Track_Clear ) )?.ClearTrack();

	/// <summary>Adds a track node. A negative max wait reuses the min wait.</summary>
	public static void Pathfinder_Track_Add( string asEntityName, string asNodeName, float afMinWaitTime = 0, float afMaxWaitTime = -1,
		string asAnimName = "", bool abLoopAnim = false )
	{
		Finder( asEntityName, nameof( Pathfinder_Track_Add ) )?.AddTrackNode( asNodeName, afMinWaitTime, afMaxWaitTime >= 0 ? afMaxWaitTime : afMinWaitTime, asAnimName, abLoopAnim );
	}

	/// <summary>Starts the track. Callback fires when a non-looping track is over.</summary>
	public static void Pathfinder_Track_Start( string asEntityName, bool abLoop = false, float afUpdateFreq = 1.0f, Action<string> asEndOfTrackCallback = null )
		=> Finder( asEntityName, nameof( Pathfinder_Track_Start ) )?.StartTrack( abLoop, afUpdateFreq, asEndOfTrackCallback );

	/// <summary>Stops the current track.</summary>
	public static void Pathfinder_Track_Stop( string asEntityName )
		=> Finder( asEntityName, nameof( Pathfinder_Track_Stop ) )?.StopTrack();

	// ================================================================ BARK MACHINE

	static SomaBarkMachine Bark( string name, string caller )
	{
		var b = Scene?.GetAllComponents<SomaBarkMachine>().FirstOrDefault( c => c.GameObject.Name == name );
		if ( b == null ) Log.Warning( $"[SOMA] Could not find barkmachine in entity '{name}' for {caller}" );
		return b;
	}

	/// <summary>Sets if the bark machine is active (affects random barks only).</summary>
	public static void BarkMachine_SetActive( string asEntityName, bool abActive )
	{
		if ( Bark( asEntityName, nameof( BarkMachine_SetActive ) ) is { } b ) b.BarkActive = abActive;
	}

	/// <summary>Plays a voice subject as a bark. Needs a higher priority to interrupt one already playing.</summary>
	public static void BarkMachine_PlayVoice( string asEntityName, string asSubject, int alPrio, float afMinDistance = -1,
		float afMaxDistance = -1, float afMaxPlayerListeningRange = -1 )
	{
		Bark( asEntityName, nameof( BarkMachine_PlayVoice ) )?.PlayVoice( asSubject, alPrio, afMinDistance, afMaxDistance, afMaxPlayerListeningRange );
	}

	// ================================================================ HEAD TRACKER

	static SomaHeadTracker Head( string name, string caller )
	{
		var h = Scene?.GetAllComponents<SomaHeadTracker>().FirstOrDefault( c => c.GameObject.Name == name );
		if ( h == null ) Log.Warning( $"[SOMA] Could not find head tracker component in entity '{name}' for {caller}" );
		return h;
	}

	/// <summary>Turns head tracking on and off.</summary>
	public static void HeadTracker_SetActive( string asEntityName, bool abX )
	{
		if ( Head( asEntityName, nameof( HeadTracker_SetActive ) ) is { } h ) h.Tracking = abX;
	}

	/// <summary>If head tracking is active.</summary>
	public static bool HeadTracker_IsActive( string asEntityName )
		=> Head( asEntityName, nameof( HeadTracker_IsActive ) )?.Tracking ?? false;

	/// <summary>Offsets the tracker angle (degrees), for characters not facing along the mesh forward vector.</summary>
	public static void HeadTracker_SetAngleOffset( string asEntityName, float afX )
	{
		if ( Head( asEntityName, nameof( HeadTracker_SetAngleOffset ) ) is { } h ) h.AngleOffset = afX * MathF.PI / 180f;
	}

	/// <summary>Sets the target of the head tracking.</summary>
	public static void HeadTracker_SetTargetEntity( string asEntityName, string asTargetEntityName )
	{
		var h = Head( asEntityName, nameof( HeadTracker_SetTargetEntity ) );
		if ( h == null ) return;
		var target = FindObject( asTargetEntityName );
		if ( target == null ) { Log.Warning( $"[SOMA] Could not find head tracker target entity '{asTargetEntityName}' for {nameof( HeadTracker_SetTargetEntity )}" ); return; }
		h.Target = target;
	}

	// ================================================================ NPC

	/// <summary>Sets the voice name for an NPC (name of a voice in the voicehandler file).</summary>
	public static void NPC_SetVoiceName( string asNpcName, string asVoiceName )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_SetVoiceName ), "prop" ) ) n.VoiceName = asVoiceName;
	}

	/// <summary>Checks if the NPC is being talked to.</summary>
	public static bool NPC_IsTalking( string asNpcName )
		=> One<SomaNpc>( asNpcName, nameof( NPC_IsTalking ), "prop" )?.IsTalking ?? false;

	/// <summary>Sets if the NPC can be talked to (interacted with).</summary>
	public static void NPC_SetCanBeTalkedTo( string asNpcName, bool abX )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_SetCanBeTalkedTo ), "prop" ) ) n.CanBeTalkedTo = abX;
	}

	/// <summary>Sets and plays the main animation. Also turns off movement animations. Transitions aren't supported yet.</summary>
	public static void NPC_SetMainAnimation( string asNpcName, string asAnim, bool abPlayTransition = true,
		Action<string, string> asCallbackFunc = null, float afFadeTime = 0.5f, bool abGlobalSpace = false )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_SetMainAnimation ), "prop" ) ) n.SetMainAnimation( asAnim, afFadeTime );
	}

	/// <summary>Plays an extra animation, then returns to the main animation.</summary>
	public static void NPC_PlayExtraAnimation( string asNpcName, string asAnim, float afFadeTime = 0.3f,
		Action<string, string> asCallbackFunc = null, bool abGlobalSpace = false )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_PlayExtraAnimation ), "prop" ) ) n.PlayExtraAnimation( asAnim, afFadeTime, asCallbackFunc );
	}

	/// <summary>Stops all animations for the NPC.</summary>
	public static void NPC_StopAllAnimations( string asNpcName, float afFadeTime = 0f )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_StopAllAnimations ), "prop" ) ) n.StopAllAnimations( afFadeTime );
	}

	/// <summary>Stops the currently playing extra animation.</summary>
	public static void NPC_StopExtraAnimation( string asNpcName, float afFadeTime = 0f )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_StopExtraAnimation ), "prop" ) ) n.StopExtraAnimation( afFadeTime );
	}

	/// <summary>Plays a face emotion: Smile/Sad/Happy/Surprised/Wink/Wondering/Angry/Worried/Scared. Stored as state until face morphs are supported.</summary>
	public static void NPC_PlayEmotion( string asNpcName, string asEmotion, float afDuration, float afWeight = 1.0f, float afFadeTime = 0.25f )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_PlayEmotion ), "prop" ) ) n.PlayEmotion( "Emotion_" + asEmotion, afDuration, afWeight, afFadeTime );
	}

	/// <summary>Moves the NPC to a path node. Callback gets (entityName, reachedEnd).</summary>
	public static void NPC_MoveToNode( string asNpcName, string asNodeName, Action<string, bool> asCallbackFunc )
	{
		foreach ( var n in All<SomaNpc>( asNpcName, nameof( NPC_MoveToNode ), "prop" ) ) n.MoveToNode( asNodeName, asCallbackFunc );
	}

	// ================================================================ AGENT SCRIPTS (Agent_Humanoid / Agent_SwimBot)

	/// <summary>Attacker callbacks: the instance variables AttackerTeleportPos / AttackerDamageCallback / AttackerCustomCallback.</summary>
	public static string Attacker_GetTeleportPos( string asAgentName ) => One<SomaAgent>( asAgentName, nameof( Attacker_GetTeleportPos ), "agent" )?.AttackerTeleportPos ?? "";
	public static string Attacker_GetDamageCallback( string asAgentName ) => One<SomaAgent>( asAgentName, nameof( Attacker_GetDamageCallback ), "agent" )?.AttackerDamageCallback ?? "";
	public static string Attacker_GetCustomCallback( string asAgentName ) => One<SomaAgent>( asAgentName, nameof( Attacker_GetCustomCallback ), "agent" )?.AttackerCustomCallback ?? "";

	/// <summary>SwimBot: _Global_SetSoundDisabled.</summary>
	public static void SwimBot_SetSoundDisabled( string asAgentName, bool abState )
	{
		foreach ( var b in All<SomaSwimBot>( asAgentName, nameof( SwimBot_SetSoundDisabled ), "swimbot" ) ) b.SoundsDisabled = abState;
	}

	// ================================================================ CRITTER

	/// <summary>Sets the entity the critter should flock around.</summary>
	public static void Critter_SetGroupEntity( string asCritter, string asGroupEntity )
	{
		var group = FindObject( asGroupEntity );
		foreach ( var c in All<SomaCritter>( asCritter, nameof( Critter_SetGroupEntity ), "critter" ) ) c.Group = group;
	}

	/// <summary>Adds an entity the critter should avoid the same way it avoids the player.</summary>
	public static void Critter_AddExtraEscapeEntity( string asCritter, string asEscapeEntity )
	{
		var escape = FindObject( asEscapeEntity );
		if ( escape == null ) { Log.Warning( $"[SOMA] Could not find escape entity with name '{asEscapeEntity}' for {nameof( Critter_AddExtraEscapeEntity )}" ); return; }

		foreach ( var c in All<SomaCritter>( asCritter, nameof( Critter_AddExtraEscapeEntity ), "critter" ) ) c.ExtraEscapeEntities.Add( escape );
	}
}
