using System;

namespace Soma;

/// <summary>
/// The Flesher (agent_flesher.hps). It teleports. Look at it and it stares back while a tone builds, jumping closer;
/// look away in time and it loses interest. Keep looking, or let it get close, and it hunts.
/// </summary>
public sealed class SomaFlesher : SomaBrain
{
	public enum Mode { Wander, Stare, Investigate, Search, Lurk, Hunt }

	const int Walk = 0, FastWalk = 1, Run = 2;
	const string Tone = "NPC_Creatures/UI/Flesher/tone";

	/// <summary>Above 1 it teleports more often (the entity's TeleportChanceModifier).</summary>
	[Property] public float TeleportChance { get; set; } = 1f;

	public override float[] Speeds => new[] { 0.7f * M * WalkSpeedMul, 1.45f * M * WalkSpeedMul, 4.2f * M * RunSpeedMul };
	public override (float, float) Gait => (1.8f, 1.7f);
	protected override string SoundSetName => "Flesher";
	protected override (float, float, float, float) Ears => (3f, 8f, 8f, 40f);

	public Mode State { get; private set; }

	TimeUntil timer, nextMove, nextTeleport, jumpToward, skipJump, nextSpot, startRunning, lostTimer, turnToPlayer;
	TimeSince sinceTeleport = 100f;
	float spot, huntCount, unwatchedStare, patience, stareTime;
	bool walking, aboutToJump, running, lost, turned;
	Vector3 goal;
	int soundPriority;
	SoundHandle tone;

	float Delay( float min, float max ) => Game.Random.Float( min, MathF.Max( min, max / MathF.Max( TeleportChance, 0.01f ) ) );

	bool Jump( Vector3 to, float fraction )
	{
		if ( !Teleport( to, fraction ) ) return false;
		sinceTeleport = 0f;
		return true;
	}

	/// <summary>NPCs have no gaze to test, so for them being seen is enough.</summary>
	bool LookedAt => watched || (hasTarget && !target.Controller.IsValid() && detected);

	protected override void Begin() => Enter( Mode.Wander );

	void Enter( Mode mode, float seconds = 0f )
	{
		if ( mode == Mode.Hunt && !recovered ) mode = Mode.Wander;
		Changed( State, mode );
		State = mode;
		StopTone();

		switch ( mode )
		{
			case Mode.Wander:
				Senses( 360f, 1f );
				Speed( Walk );
				nextMove = Game.Random.Float( 0.3f, 3f );
				nextTeleport = 1f;
				spot = 0f;
				Bark( sounds.Idle );
				break;

			case Mode.Stare:
				Senses( 360f, 1f );
				Stop();
				Speed( Walk );
				unwatchedStare = stareTime = 0f;
				patience = playerHealth < 0.4f ? Game.Random.Float( 5f, 10f )
					: distance < 5.5f ? Game.Random.Float( 5f, 9f ) : Game.Random.Float( 8f, 15f );
				aboutToJump = turned = false;
				turnToPlayer = 1f;
				nextTeleport = Game.Random.Float( 1f, 10f );
				skipJump = 0f;
				Say( sounds.Spot, 3 );
				Bark( sounds.Search );
				break;

			case Mode.Investigate:
				Senses( 360f, 2f );
				Stop();
				Speed( Walk );
				walking = false;
				timer = 2f;
				nextTeleport = Delay( 3f, 8f );
				nextMove = Game.Random.Float( 18f, 23f );
				Say( sounds.Hears, 2 );
				Bark( sounds.Search );
				break;

			case Mode.Search:
				Senses( 360f, 1f );
				agent.ResetPlayerDetectionState();
				detected = false;
				goal = target.Feet;
				Speed( Walk );
				Go( goal );
				nextTeleport = Delay( 1f, 3f );
				Bark( sounds.Search );
				break;

			case Mode.Lurk:
				Stop();
				Speed( Walk );
				timer = seconds;
				Bark( sounds.Idle );
				break;

			case Mode.Hunt:
				Senses( 360f, 2f );
				Speed( FastWalk );
				running = lost = false;
				startRunning = Game.Random.Float( 0.5f, 1f );
				nextTeleport = Delay( 3f, 5f );
				lastKnown = target.Feet;
				Go( lastKnown );
				Say( sounds.StartHunt, 4 );
				Bark( sounds.Hunt );
				break;
		}
	}

	protected override void Think( float delta )
	{
		if ( State != Mode.Stare ) huntCount = MathF.Max( 0f, huntCount - delta * 0.15f );

		// The script lifts its effect colour to 1 + 15x the video distortion while the player stares back; this is the same curve, a
		// lot gentler because the glow is boosted already.
		var stare = State == Mode.Stare && LookedAt ? MathF.Min( huntCount / (3f * 0.35f), 1f ) : 0f;
		SomaEffects.For( GameObject ).Set( 1f + 5f * stare );
		if ( State is not (Mode.Stare or Mode.Hunt) ) Notice();

		switch ( State )
		{
			case Mode.Wander: Wander(); break;
			case Mode.Stare: Stare( delta ); break;
			case Mode.Investigate: Investigate(); break;
			case Mode.Search: Search(); break;

			case Mode.Lurk:
				if ( timer ) Enter( Mode.Wander );
				break;

			case Mode.Hunt: Hunt(); break;
		}
	}

	/// <summary>Being looked at for a second or so starts the stare.</summary>
	void Notice()
	{
		if ( !nextSpot ) return;
		nextSpot = 0.1f;

		if ( LookedAt && playerHealth > 0.55f && distance < 5f ) spot = 1f;
		else spot = Math.Clamp( spot + (LookedAt ? 0.075f : -0.01f), 0f, 1f );

		if ( LookedAt && spot >= 1f && recovered && distance < 40f ) Enter( Mode.Stare );
	}

	void Wander()
	{
		Speed( distance > 22f && distance < 60f ? Run : distance > 15f && distance < 60f ? FastWalk : Walk );

		if ( !mover.Moving && nextMove )
		{
			if ( RandomPoint( home, 3f, 18f, out var point ) ) Go( point );
			nextMove = Game.Random.Float( 4f, 9f );
		}

		// Now and then, when you're near, it skips ahead.
		if ( !nextTeleport ) return;
		nextTeleport = 1f;
		if ( distance < 8f && mover.Moving && Game.Random.Int( 0, 10 ) == 0 && Jump( mover.Goal, Game.Random.Float( 0.3f, 0.5f ) ) )
			nextTeleport = 6f;
	}

	void Stare( float delta )
	{
		stareTime += delta;
		unwatchedStare = LookedAt ? 0f : unwatchedStare + delta;
		if ( unwatchedStare > patience ) { Enter( Mode.Wander ); return; }

		// The build up to a hunt: faster when close, and when you move.
		const float Full = 3f;
		if ( LookedAt && recovered )
		{
			var mul = 0.5f + 0.5f * (1f - MathF.Min( distance / 15f, 1f ));
			if ( distance < 2.5f ) mul *= 2f;
			if ( distance < 1.5f ) mul *= 2f;
			if ( playerSpeed > 1.5f ) mul += 0.25f * (playerSpeed - 1.5f);
			if ( distance < 2.7f && sinceTeleport > 1.5f && playerHealth > 0.35f && sinceKnockdown > 20f ) huntCount += 2f;
			if ( sinceTeleport < 1.5f ) mul *= 0.75f;
			huntCount += delta * mul;
			if ( huntCount >= Full ) { huntCount = 0f; Enter( Mode.Hunt ); return; }
		}
		else huntCount = MathF.Max( 0f, MathF.Min( huntCount, Full - 0.75f ) - delta * 0.15f );

		UpdateTone( MathF.Min( huntCount / (Full * 0.35f), 1f ) );

		if ( turnToPlayer )
		{
			if ( !turned ) { turned = true; Say( sounds.Hears, 2 ); }
			if ( AngleTo( target.Feet ) > 50f ) Face( target.Feet );
		}

		if ( sinceState > 2f && !detected && !LookedAt && sinceTeleport > 3f )
		{
			var wary = playerHealth < 0.55f || sinceKnockdown < 120f || stareTime > 30f || distance < 7f;
			Enter( wary ? Mode.Wander : Mode.Search );
			return;
		}

		if ( LookedAt && !aboutToJump && skipJump && recovered )
		{
			// Easing (quintic in and out) makes the wait either very short or very long.
			var r = Game.Random.Float( 0f, 1f );
			var eased = r < 0.5f ? 16f * MathF.Pow( r, 5 ) : 1f - MathF.Pow( -2f * r + 2f, 5 ) / 2f;
			jumpToward = 0.2f + 2.8f * eased;
			aboutToJump = true;
		}

		if ( aboutToJump && jumpToward )
		{
			aboutToJump = false;
			if ( LookedAt )
			{
				if ( distance > 4f )
				{
					if ( !Jump( target.Feet, Game.Random.Float( 0.3f, 0.6f ) ) ) Jump( target.Feet, 0.8f );
					skipJump = Game.Random.Float( 3f, 6f );
				}
			}
			else JumpAway( 9f, 15f );
		}

		if ( !nextTeleport ) return;
		if ( stareTime > (playerHealth < 0.55f || sinceKnockdown < 60f ? 10f : 30f) ) { Enter( Mode.Wander ); return; }

		var next = Game.Random.Float( 3f, 12f );
		if ( Game.Random.Int( 0, 2 ) == 0 ) next *= 0.5f;
		nextTeleport = next;
		if ( !LookedAt ) JumpAway( 3f, Game.Random.Int( 0, 2 ) != 0 ? 7f : 15f );
	}

	/// <summary>Reappear somewhere else around the player.</summary>
	void JumpAway( float min, float max )
	{
		if ( RandomPoint( target.Feet, min, max, out var point ) && Jump( point, 1f ) ) skipJump = Game.Random.Float( 3f, 6f );
	}

	void UpdateTone( float amount )
	{
		amount = 1f - MathF.Pow( 1f - Math.Clamp( amount, 0f, 1f ), 3f );
		if ( !LookedAt || CameraDistance > 30f ) amount = 0f;

		if ( amount <= 0f ) { StopTone(); return; }
		if ( !tone.IsValid() || tone.IsStopped ) tone = SomaAudio.Play2D( Tone, amount, loop: true );
		if ( tone.IsValid() ) tone.Volume = amount;
	}

	void StopTone()
	{
		if ( tone.IsValid() ) tone.Stop( 1.5f );
		tone = null;
	}

	protected override void Silence() => StopTone();

	void Investigate()
	{
		Speed( distance > 15f ? Run : distance > 8f ? FastWalk : Walk );

		// Getting this close it goes quiet and waits for you to look.
		if ( distance < 5.5f ) { Enter( Mode.Lurk, playerHealth > 0.6f ? Game.Random.Float( 3f, 6f ) : Game.Random.Float( 1f, 3f ) ); return; }
		if ( nextMove ) { Enter( Mode.Wander ); return; }

		if ( !walking )
		{
			Face( goal );
			if ( !timer ) return;
			walking = true;
			Go( goal );
			timer = 2f;
			return;
		}

		if ( nextTeleport )
		{
			Jump( goal, 0.5f );
			nextTeleport = Delay( 2f, 8f );
		}

		if ( timer && !mover.Moving ) Enter( Mode.Lurk, Game.Random.Float( 1f, 4f ) );
	}

	void Search()
	{
		if ( distance < 5.5f ) { Enter( Mode.Lurk, playerHealth > 0.6f ? Game.Random.Float( 3f, 6f ) : Game.Random.Float( 1f, 3f ) ); return; }

		if ( nextTeleport )
		{
			Jump( goal, 0.5f );
			nextTeleport = Delay( 3f, 10f );
		}

		if ( sinceState > 1f && !mover.Moving ) Enter( Mode.Lurk, Game.Random.Float( 1f, 4f ) );
	}

	void Hunt()
	{
		if ( !running && (startRunning || distance < 3f) )
		{
			running = true;
			Jump( target.Feet, 0.5f );
			nextTeleport = Delay( 3f, 5f );
		}
		if ( running ) Speed( Run );

		if ( Attack() ) return;

		if ( nextTeleport )
		{
			Jump( target.Feet, 0.5f );
			nextTeleport = Delay( 3f, 5f );
		}

		if ( detected || LookedAt ) { lost = false; Chase( target.Feet ); return; }

		if ( mover.Moving && FlatDistance( lastKnown ) > 1.5f ) { Chase( lastKnown ); return; }
		if ( !lost ) { lost = true; lostTimer = 1.5f; }
		else if ( lostTimer ) Enter( Mode.Search );
	}

	protected override void Heard( Vector3 position, int priority )
	{
		// It only goes to look when the noise was made near the player it is after (gunfire always counts).
		if ( priority < 5 && (position - target.Feet).Length > 8f * M ) return;

		if ( State is Mode.Wander or Mode.Lurk )
		{
			goal = position;
			soundPriority = priority;
			Enter( Mode.Investigate );
		}
		else if ( State == Mode.Investigate && priority > soundPriority )
		{
			goal = position;
			soundPriority = priority;
			walking = false;
			timer = 2f;
			Stop();
		}
	}

	protected override void Provoked()
	{
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	protected override void Hit( bool fatal ) => Enter( Mode.Lurk, Game.Random.Float( 5f, 7f ) );

	protected override (string, float, int) Music()
	{
		if ( State == Mode.Hunt ) return (sounds.HuntMusic, sounds.HuntVolume, SomaMusic.Hunt);
		var on = recovered && Ambience( State is Mode.Wander or Mode.Lurk, 6.5f, 10f, 17f );
		return (on ? sounds.AmbientMusic : null, sounds.AmbientVolume, SomaMusic.Ambient);
	}
}
