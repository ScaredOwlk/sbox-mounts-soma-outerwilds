using System;

namespace Soma;

/// <summary>A looping sound that follows its creature, started and stopped on demand.</summary>
sealed class SomaLoopSound
{
	SoundHandle handle;
	TimeUntil retry;

	public void Set( string eventName, bool on, Vector3 position, float range )
	{
		if ( on && !handle.IsValid() && retry )
		{
			handle = SomaAudio.PlayAt( eventName, position, 1f, loop: true, range: range );
			retry = 2f; // an event that can't be found is not looked up every frame
		}
		else if ( !on && handle.IsValid() )
		{
			handle.Stop( 0.5f );
			handle = null;
		}

		if ( handle.IsValid() ) handle.Position = position;
	}

	public void Stop()
	{
		if ( handle.IsValid() ) handle.Stop( 0.4f );
		handle = null;
	}
}

/// <summary>
/// The Leviathan (agent_swimbot_leviathan.hps). It circles the player at a distance, and the longer the player stays
/// in the open and noticed the more it builds up, until it charges. Hit from the front it dashes.
/// </summary>
public sealed class SomaLeviathan : SomaBrain
{
	public enum Mode { Circle, Hunt }

	const int CircleSlow = 1, CircleNormal = 2, CircleFast = 3, CatchUp = 4, HuntSpeed = 5, HuntDash = 6;

	const string Bank = "bank:NPC_Creatures_Vocalisations_Leviathan/";
	const string SearchBark = Bank + "leviathan_search_";
	const string HuntBark = Bank + "leviathan_hunt_0";
	const string IntenseBark = Bank + "leviathan_hunt_intense_";
	const string MoveLoop = "NPC_Creatures/Foley/Underwater/Leviathan/moving";

	public override float[] Speeds => new[]
	{
		2.5f * M * WalkSpeedMul, 2.5f * M * WalkSpeedMul, 4.5f * M * WalkSpeedMul, 6f * M * WalkSpeedMul,
		12f * M * WalkSpeedMul, 5.75f * M * RunSpeedMul, 9.75f * M * RunSpeedMul,
	};

	public override (float, float) Gait => (300f, 300f);
	protected override string SoundSetName => "Leviathan";
	protected override (float, float, float, float) Ears => (4f, 10f, 12f, 50f);

	public Mode State { get; private set; }

	readonly SomaLoopSound loop = new();
	SomaNpcLights lights;

	TimeUntil nextHeight, nextAttract, nextCheck, catchUp, retreat;
	float wantedHeight, attractMul = 1f, buildUp, buildMax = 10f;
	bool buildActive, firstBuild = true;
	int lastAttract = -1;
	Vector3 retreatPosition;

	protected override void OnStart()
	{
		base.OnStart();
		if ( !Enabled ) return;

		// Its own loop sound, so the construct worker's isn't played for it.
		var swim = GetComponent<SomaSwimBot>();
		if ( swim.IsValid() ) swim.SoundsDisabled = true;

		AttackDistance = 3.6f * M;
		AttackDamage = 45f;
		mover.Acceleration3D = 5.3f * M;
		mover.PitchAmount = 0.7f;
		mover.WallLookAhead = 4.75f * M;
		mover.WallStrength = 12f;
		mover.BodyRadius = MathF.Min( mover.BodyRadius, 1f * M );
		mover.BankingAngleMul = 0.05f;
		mover.BankingMaxAngle = 35f * MathF.PI / 180f;
		mover.BankingSpeedMul = 2f;
		mover.BankingMaxSpeed = 0.3f;
		wantedHeight = WorldPosition.z;
	}

	protected override void Begin() => Enter( Mode.Circle );

	void Enter( Mode mode )
	{
		Changed( State, mode );
		State = mode;
		Senses( 230f, 1f );

		switch ( mode )
		{
			case Mode.Circle:
				mover.WallAvoidance = true;
				mover.PitchAmount = 0.7f;
				Speed( CircleNormal );
				Bark( new SomaBark( SearchBark, 7f, 12f ) );
				UpdateHeight();
				nextHeight = 0.5f;
				nextAttract = 1.5f;
				nextCheck = 0.5f;
				catchUp = 0f;
				attractMul = 1f;
				break;

			case Mode.Hunt:
				mover.PitchAmount = 1f;
				Speed( HuntSpeed );
				PlayClip( "rush" );
				Bark( new SomaBark( playerHealth < 0.5f || knockdowns > 0 ? IntenseBark : HuntBark, 6f, 12f ) );
				Say( IntenseBark, 4 );
				buildActive = false;
				break;
		}
	}

	protected override void Think( float delta )
	{
		loop.Set( MoveLoop, true, WorldPosition, 40f );

		if ( !lights.IsValid() ) lights = GetComponent<SomaNpcLights>();
		if ( lights.IsValid() ) lights.Notice( State == Mode.Hunt || buildActive, delta );

		if ( !hasTarget )
		{
			if ( State != Mode.Circle ) Enter( Mode.Circle );
			if ( !mover.Moving ) Go( WorldPosition + Game.Random.VectorInSphere( 20f * M ) );
			return;
		}

		if ( State == Mode.Circle ) Circle(); else HuntPlayer();
	}

	// ---- Circling ------------------------------------------------------------------------------------------------

	/// <summary>It cruises five metres above whatever is underneath it.</summary>
	void UpdateHeight()
	{
		var from = WorldPosition + Vector3.Up * 5f * M;
		var hit = Scene.Trace.Ray( from, from + Vector3.Down * 100f * M )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "npc" ).Run();
		if ( hit.Hit ) wantedHeight = hit.HitPosition.z + 5f * M;
	}

	void Circle()
	{
		var retreating = !retreat;
		var centre = retreating ? retreatPosition : target.Feet;
		var dist = (centre - WorldPosition).Length / M;

		if ( nextHeight ) { UpdateHeight(); nextHeight = 0.5f; }
		if ( nextAttract ) ChangeAttraction();
		if ( nextCheck ) { HuntCheck(); nextCheck = 0.1f; if ( State != Mode.Circle ) return; }

		// A player running away gets caught up with.
		if ( !retreating && dist > 25f && playerSpeed > 3.5f && catchUp ) catchUp = 3f;
		var catching = !catchUp;

		var maxDistance = buildUp > 0f ? 10f : 30f;
		var attract = Math.Clamp( MathF.Max( dist - 5f, 0f ) / maxDistance, 0f, 1f ) * attractMul;
		if ( catching || dist < 5f || buildUp > 0f || retreating ) attract = 1f;

		var forward = mover.FacingRotation.Forward.WithZ( 0 ).Normal;
		var current = WorldPosition.WithZ( wantedHeight );
		var wanted = (centre.WithZ( wantedHeight ) - current).Normal;
		var direction = wanted * attract + forward * (1f - attract);
		if ( direction.Length > 0.05f ) Go( current + direction.Normal * 2f * M );

		if ( catching ) Speed( CatchUp );
		else if ( dist > 15f && attract > 0f ) Speed( CircleFast );
		else if ( dist > 5f || buildUp > 0f ) Speed( CircleNormal );
		else Speed( CircleSlow );
	}

	/// <summary>Sometimes it turns away, sometimes it comes straight in (AttractMulChange).</summary>
	void ChangeAttraction()
	{
		var roll = Game.Random.Int( 0, 2 );
		float next;
		if ( roll == 0 && lastAttract != 0 ) { attractMul = -1f; next = Game.Random.Float( 2f, 8f ); }
		else if ( roll == 1 && lastAttract != 1 ) { attractMul = 3f; next = Game.Random.Float( 3f, 6f ); }
		else { attractMul = 1f; next = Game.Random.Float( 2f, 6f ); }
		lastAttract = roll;
		nextAttract = next;
	}

	/// <summary>Noticed and in the open for long enough, and it charges.</summary>
	void HuntCheck()
	{
		if ( detected && catchUp && recovered )
		{
			var wary = 1f;
			if ( knockdowns > 0 )
			{
				if ( playerHealth < 0.3f ) wary = 0.175f;
				else if ( playerHealth <= 0.5f ) wary = 0.4f;
				else if ( playerHealth <= 0.67f ) wary = 0.75f;
			}

			buildUp += 0.1f * wary;
			if ( buildUp > buildMax ) { Enter( Mode.Hunt ); return; }
		}
		else if ( buildUp > 0f ) buildUp -= 0.05f;

		if ( !buildActive && buildUp > 2.5f )
		{
			buildActive = true;
			buildMax = (playerHealth > 0.68f || knockdowns == 0) && !firstBuild && Game.Random.Int( 0, 2 ) == 0 ? 5f : 10f;
			firstBuild = false;
		}
		if ( buildActive && buildUp <= 0f ) buildActive = false;
	}

	// ---- Hunting -------------------------------------------------------------------------------------------------

	void HuntPlayer()
	{
		if ( Attack() ) return;

		var toPlayer = (target.Feet - WorldPosition).Normal;
		var facing = Vector3.Dot( mover.FacingRotation.Forward, toPlayer );

		// Close and facing it: a straight dash that ignores the walls.
		if ( distance < 6f && facing > 0.6f )
		{
			mover.WallAvoidance = false;
			Speed( HuntDash );
			Go( target.Feet );
		}
		else
		{
			mover.WallAvoidance = true;
			Speed( HuntSpeed );
			Go( target.Feet );
		}

		// It always charges for two seconds, then gives up if it can't see the player.
		if ( sinceState > 2f && !detected ) Enter( Mode.Circle );
	}

	// ---- Brain hooks ---------------------------------------------------------------------------------------------

	protected override void Heard( Vector3 position, int priority )
	{
		if ( State == Mode.Circle && priority >= 3 ) buildUp += 0.5f;
	}

	protected override void Provoked()
	{
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	protected override void Hit( bool fatal )
	{
		// It grabs and screeches, then backs off so the player has a moment.
		Say( Bank + "lev_pickup_screech_01", 5 );
		SomaAudio.Play2D( Bank + "lev_pickup_simon_impact_01", 0.8f );

		buildUp = 0f;
		retreatPosition = WorldPosition + (WorldPosition - target.Feet).WithZ( 0 ).Normal * 20f * M;
		retreat = 5f;
		Enter( Mode.Circle );
	}

	protected override (string, float, int) Music()
	{
		if ( State == Mode.Hunt ) return ("NPC_creature_attack_brutal", 0.75f, SomaMusic.Hunt);
		if ( buildActive ) return ("NPC_Creature_Attack", 0.75f, SomaMusic.Alert);
		return (null, 0f, 0);
	}

	protected override void Silence() => loop.Stop();
}

/// <summary>
/// The infected construct worker (agent_construct_worker.hps). Always aggressive here: it spots you, stares, stalks at
/// six to ten metres getting more tempted, then hunts. Its voice is loose .ogg files, see <see cref="SomaLooseVoice"/>.
/// </summary>
public sealed class SomaWorker : SomaBrain
{
	public enum Mode { Wander, Investigate, Stare, Stalk, Hunt, Search }

	const int Wander = 0, Dash = 1, Fast = 2, Slow = 3, StalkSpeed = 4, HuntSlow = 5, HuntNormal = 6, HuntFast = 7, Attacking = 8, StareSpeed = 9;

	/// <summary>Folder under lang/eng/voices, and the file name pattern ({0} is the subject). Set by the prefab.</summary>
	[Property] public string VoiceFolder { get; set; }
	[Property] public string VoicePrefix { get; set; }

	public override float[] Speeds => new[]
	{
		1.2f * M * WalkSpeedMul, 4.2f * M * RunSpeedMul, 2.9f * M * WalkSpeedMul, 0.6f * M * WalkSpeedMul, 1.3f * M * WalkSpeedMul,
		1.25f * M * WalkSpeedMul, 3.6f * M * RunSpeedMul, 8.8f * M * RunSpeedMul, 5.8f * M * RunSpeedMul, 1.2f * M * WalkSpeedMul,
	};

	public override (float, float) Gait => (3f, 2.4f);
	protected override string SoundSetName => "Worker";
	protected override (float, float, float, float) Ears => (4f, 10f, 12f, 50f);

	public Mode State { get; private set; }

	SomaNpcLights lights;
	TimeUntil nextMove, stareEnd, temptEnd, huntEnd, searchEnd, investigateEnd;
	TimeSince sinceSeen;
	bool temptStarted, tempted, stalkedBefore;
	Vector3 soundPosition;

	// Voice: one line at a time, higher priority cuts in, plus a repeating bark for the current state.
	SoundHandle speech;
	int speechPriority;
	string barkSubject;
	float barkMin, barkMax;
	TimeUntil nextBark;

	Vector3 Mouth => WorldPosition + Vector3.Up * 60f;
	bool Speaking => speech.IsValid() && speech.IsPlaying;

	protected override void OnStart()
	{
		base.OnStart();
		if ( !Enabled ) return;

		AttackDistance = 1.8f * M;
		AttackDamage = 20f; // the script's attack meter takes 0.2
		mover.Acceleration3D = 6f * M;
	}

	protected override void Begin() => Enter( Mode.Wander );

	// ---- Voice -----------------------------------------------------------------------------------------------------

	void Speak( string subject, int priority )
	{
		if ( string.IsNullOrEmpty( VoiceFolder ) || string.IsNullOrEmpty( VoicePrefix ) ) return;
		if ( Speaking && priority <= speechPriority ) return;

		var handle = SomaLooseVoice.PlayAt( VoiceFolder, string.Format( VoicePrefix, subject ), Mouth, 1f, 20f );
		if ( !handle.IsValid() ) return;

		if ( Speaking ) speech.Stop( 0.15f );
		speech = handle;
		speechPriority = priority;
	}

	void SetBark( string subject, float min, float max )
	{
		barkSubject = subject;
		barkMin = min;
		barkMax = max;
		nextBark = Game.Random.Float( 0.5f, MathF.Max( 0.6f, min ) );
	}

	void UpdateVoice()
	{
		if ( Speaking ) { speech.Position = Mouth; return; }
		if ( barkSubject == null || !nextBark ) return;

		Speak( barkSubject, 0 );
		nextBark = Game.Random.Float( barkMin, MathF.Max( barkMin, barkMax ) ) + 1f;
	}

	protected override void Silence()
	{
		if ( speech.IsValid() ) speech.Stop( 0.3f );
		speech = null;
		barkSubject = null;
	}

	// ---- States ----------------------------------------------------------------------------------------------------

	void Enter( Mode mode )
	{
		var previous = State;
		Changed( State, mode );
		State = mode;

		switch ( mode )
		{
			case Mode.Wander:
				Senses( 160f, 1f );
				Speed( Wander );
				nextMove = Game.Random.Float( 0.5f, 3f );
				SetBark( "idle", 6f, 14f );
				if ( previous is Mode.Stalk or Mode.Search ) Speak( "stalkend", 1 );
				break;

			case Mode.Investigate:
				Senses( 360f, 2f );
				Speed( Fast );
				Go( soundPosition );
				investigateEnd = 10f;
				SetBark( null, 0f, 0f );
				Speak( "alertbeforeseen", 2 );
				break;

			case Mode.Stare:
				Senses( 240f, 1.5f );
				Stop();
				Speed( StareSpeed );
				Face( target.Feet );
				stareEnd = Game.Random.Float( 1.2f, 2.5f );
				SetBark( null, 0f, 0f );
				Speak( "alert", 3 );
				break;

			case Mode.Stalk:
				Senses( 360f, 1f );
				temptStarted = tempted = false;
				SetBark( "stalk", 4f, 9f );
				Speak( stalkedBefore ? "stalkstart" : "stalkfirststart", 3 );
				stalkedBefore = true;
				break;

			case Mode.Hunt:
				Senses( 360f, 2f );
				Speed( HuntNormal );
				SetBark( "tempted", 3f, 6f );
				Speak( "alert", 4 );
				break;

			case Mode.Search:
				Senses( 360f, 1.5f );
				Speed( Fast );
				Go( lastKnown );
				searchEnd = Game.Random.Float( 12f, 20f );
				SetBark( "idle", 5f, 10f );
				Speak( "searchstart", 2 );
				break;
		}
	}

	protected override void Think( float delta )
	{
		UpdateVoice();

		if ( !lights.IsValid() ) lights = GetComponent<SomaNpcLights>();
		if ( lights.IsValid() ) lights.Notice( State is Mode.Stalk or Mode.Hunt or Mode.Stare, delta );

		if ( hasTarget && detected ) sinceSeen = 0f;

		if ( !hasTarget )
		{
			if ( State != Mode.Wander ) Enter( Mode.Wander );
			Drift();
			return;
		}

		switch ( State )
		{
			case Mode.Wander:
				if ( detected && recovered ) { Enter( Mode.Stare ); break; }
				Drift();
				break;

			case Mode.Investigate:
				if ( detected && recovered ) { Enter( Mode.Stare ); break; }
				if ( !mover.Moving || investigateEnd ) Enter( Mode.Wander );
				break;

			case Mode.Stare:
				Face( target.Feet );
				if ( !detected && sinceState > 1f ) { Enter( Mode.Search ); break; }
				if ( stareEnd ) Enter( Mode.Stalk );
				break;

			case Mode.Stalk: Stalk(); break;
			case Mode.Hunt: HuntPlayer(); break;

			case Mode.Search:
				if ( detected && recovered )
				{
					Speak( "searchfound", 3 );
					Enter( distance < 10f ? Mode.Hunt : Mode.Stare );
					break;
				}
				if ( searchEnd ) Enter( Mode.Wander );
				break;
		}
	}

	void Drift()
	{
		if ( mover.Moving || !nextMove ) return;
		Speed( Wander );
		Go( WorldPosition + Game.Random.VectorInSphere( 8f * M ) );
		nextMove = Game.Random.Float( 2f, 6f );
	}

	/// <summary>Hover six to ten metres off, getting more tempted, then go in.</summary>
	void Stalk()
	{
		if ( !detected && sinceSeen > 5f ) { Enter( Mode.Search ); return; }

		if ( distance < 6f && recovered ) { Enter( Mode.Hunt ); return; }

		if ( distance < 10f && !temptStarted )
		{
			temptStarted = true;
			temptEnd = Game.Random.Float( 5f, 9f );
		}
		if ( temptStarted && !tempted && temptEnd )
		{
			tempted = true;
			huntEnd = Game.Random.Float( 5f, 8f );
			SetBark( "tempted", 2f, 5f );
		}
		if ( tempted && huntEnd && distance < 10f && recovered ) { Enter( Mode.Hunt ); return; }

		if ( distance > 9f )
		{
			Speed( distance > 10f ? Fast : StalkSpeed );
			Chase( target.Feet );
		}
		else
		{
			Stop();
			Face( target.Feet );
		}
	}

	void HuntPlayer()
	{
		if ( Attack() ) return;

		// Closing in on a sprint once it is near, a steady chase before that.
		Speed( distance < 8f ? HuntFast : HuntNormal );
		Chase( target.Feet );

		if ( !recovered ) { Enter( Mode.Stalk ); return; }
		if ( !detected && sinceSeen > 4f ) Enter( Mode.Search );
	}

	// ---- Brain hooks -----------------------------------------------------------------------------------------------

	protected override void Heard( Vector3 position, int priority )
	{
		switch ( State )
		{
			case Mode.Wander:
				soundPosition = position;
				Enter( Mode.Investigate );
				break;
			case Mode.Investigate:
			case Mode.Search:
				soundPosition = lastKnown = position;
				Go( position );
				break;
		}
	}

	protected override void Provoked()
	{
		if ( State != Mode.Hunt ) Enter( Mode.Hunt );
	}

	protected override void Hit( bool fatal ) => Enter( Mode.Stalk );

	protected override (string, float, int) Music()
	{
		if ( State == Mode.Hunt ) return ("NPC_Construct_Attack", 0.55f, SomaMusic.Hunt);
		if ( State is Mode.Stalk or Mode.Stare or Mode.Search ) return ("NPC_Construct_Stalk", 0.55f, SomaMusic.Alert);
		return (null, 0f, 0);
	}
}

/// <summary>
/// Kate's robot (agent_swimbot_kate.hps). Friendly: wanders talking to herself, comes to the player when she notices
/// them and hovers close, and bolts if she is shot at. Any model with "kate" in its name gets this.
/// </summary>
public sealed class SomaKate : SomaBrain
{
	public enum Mode { Wander, Follow, Close, Flee, Cower }

	const int FollowSpeed = 0, WanderSpeed = 1, WanderTalking = 2, CloseSpeed = 3, FleeSpeed = 4, Sprint = 5;

	const string Talk = "NPC_Kate/talk/katebot_idle_talk";
	const string Scared = "NPC_Kate/talk/katebot_cower";
	const string Playful = "NPC_Kate/talk/katebot_playful_talk";
	const string Engine = "NPC_Kate/katebot_engine/katebot_engine";

	public override float[] Speeds => new[]
	{
		3.5f * M * RunSpeedMul, 0.75f * M * WalkSpeedMul, 1.5f * M * WalkSpeedMul, 0.5f * M * WalkSpeedMul, 4f * M * RunSpeedMul, 5f * M * RunSpeedMul,
	};

	public override (float, float) Gait => (300f, 300f);
	protected override string SoundSetName => "Kate";
	protected override (float, float, float, float) Ears => (3f, 8f, 10f, 50f);

	public Mode State { get; private set; }

	readonly SomaLoopSound engine = new();
	TimeUntil nextMove, fleeEnd, cowerEnd, calm;
	TimeSince sinceSeen = 100f;

	protected override void OnStart()
	{
		base.OnStart();
		if ( !Enabled ) return;

		var swim = GetComponent<SomaSwimBot>();
		if ( swim.IsValid() ) swim.SoundsDisabled = true;
		mover.Acceleration3D = 3f * M;
	}

	protected override void Begin() => Enter( Mode.Wander );

	void Enter( Mode mode )
	{
		Changed( State, mode );
		State = mode;

		switch ( mode )
		{
			case Mode.Wander:
				Senses( 200f, 1f );
				Speed( WanderTalking );
				nextMove = Game.Random.Float( 0.5f, 2f );
				Bark( new SomaBark( Talk, 8f, 15f ) );
				break;

			case Mode.Follow:
				Speed( FollowSpeed );
				Bark( new SomaBark( Talk, 8f, 15f ) );
				break;

			case Mode.Close:
				Speed( CloseSpeed );
				Bark( new SomaBark( Playful, 10f, 20f ) );
				break;

			case Mode.Flee:
				Speed( Sprint );
				fleeEnd = 6f;
				Bark( default );
				Say( Scared, 3 );
				if ( hasTarget ) Go( WorldPosition + (WorldPosition - target.Feet).Normal * 15f * M );
				break;

			case Mode.Cower:
				Stop();
				Speed( FleeSpeed );
				cowerEnd = 4f;
				calm = 20f; // doesn't come back for a while
				Bark( default );
				Say( Scared, 2 );
				break;
		}
	}

	protected override void Think( float delta )
	{
		engine.Set( Engine, mover.CurrentVelocity.Length / M > 0.2f, WorldPosition, 20f );

		if ( hasTarget && detected ) sinceSeen = 0f;

		switch ( State )
		{
			case Mode.Wander:
				if ( hasTarget && detected && distance < 20f && calm ) { Enter( Mode.Follow ); break; }
				if ( mover.Moving || !nextMove ) break;
				Go( WorldPosition + Game.Random.VectorInSphere( 6f * M ) );
				nextMove = Game.Random.Float( 2f, 6f );
				break;

			case Mode.Follow:
				if ( !hasTarget || sinceSeen > 8f ) { Enter( Mode.Wander ); break; }
				if ( distance < 3f ) { Enter( Mode.Close ); break; }
				Speed( distance > 8f ? FollowSpeed : CloseSpeed );
				Chase( target.Feet + Vector3.Up * 1.2f * M );
				break;

			case Mode.Close:
				if ( !hasTarget || sinceSeen > 8f ) { Enter( Mode.Wander ); break; }
				if ( distance > 5f ) { Enter( Mode.Follow ); break; }
				Stop();
				Face( target.Feet );
				break;

			case Mode.Flee:
				if ( fleeEnd || !mover.Moving ) Enter( Mode.Cower );
				break;

			case Mode.Cower:
				if ( cowerEnd ) Enter( Mode.Wander );
				break;
		}
	}

	protected override void Heard( Vector3 position, int priority )
	{
		// A loud noise makes her go and look.
		if ( State == Mode.Wander && priority >= 3 && calm ) Go( position );
	}

	protected override void Provoked()
	{
		if ( State is not (Mode.Flee or Mode.Cower) ) Enter( Mode.Flee );
	}

	protected override void Hit( bool fatal ) { } // Kate never attacks

	protected override (string, float, int) Music() => (null, 0f, 0);

	protected override void Silence() => engine.Stop();
}
