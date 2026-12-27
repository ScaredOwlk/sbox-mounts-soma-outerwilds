using System;

namespace Soma;

/// <summary>A voice event repeated every so often while a creature is in one state.</summary>
public record struct SomaBark( string Event, float Min, float Max );

/// <summary>Which sounds and music a creature uses, copied from its agent script.</summary>
sealed class SomaSoundSet
{
	public SomaBark Idle, Search, Hunt, Dormant;
	public string Spot, Hears, InvestigateOver, StartHunt, Lose, Kill;
	public string AmbientMusic, AlertMusic, HuntMusic;
	public float AmbientVolume, AlertVolume, HuntVolume;

	const string V = "NPC_Creatures/Vocalisations/InWorld/";

	/// <summary>Robothead's own bank, addressed by sample name.</summary>
	const string R = "bank:NPC_Creatures_Vocalisations_Robothead/";

	public static SomaSoundSet For( string creature ) => creature switch
	{
		"Remade" => new()
		{
			Dormant = new( $"{R}heavy_breathing;{R}quick_breathing;{R}erratic_breathing;{R}giggle", 0, 3 ),
			Idle = new( V + "Robothead/giggle", 2, 14 ),
			Search = new( V + "Robothead/erratic_breathing", 2, 8 ),
			Hunt = new( V + "Robothead/loud_scream", 2, 4 ),
			AmbientMusic = "NPC_robotheadgirl_ambient", AmbientVolume = 0.75f,
			AlertMusic = "NPC_robotheadgirl_stalk", AlertVolume = 0.95f,
			HuntMusic = "NPC_robotheadgirl_attack", HuntVolume = 0.75f,
		},
		"DeepseaSuit" => new()
		{
			Idle = new( V + "Deepsea_Suit/idle", 4, 12 ),
			Search = new( V + "Deepsea_Suit/search", 3, 7 ),
			Hunt = new( V + "Deepsea_Suit/hunt", 2, 4 ),
			Spot = V + "Deepsea_Suit/hears_something",
			Hears = V + "Deepsea_Suit/hears_something",
			InvestigateOver = V + "Deepsea_Suit/investigate_over",
			StartHunt = V + "Deepsea_Suit/hunt",
			Kill = "NPC_Creatures/Foley/InWorld/Deepsea_Diver/kill_anim",
			AmbientMusic = "NPC_deepseadiver_ambient", AmbientVolume = 0.75f,
			AlertMusic = "NPC_deepseadiver_stalk", AlertVolume = 0.75f,
			HuntMusic = "NPC_deepseadiver_attack", HuntVolume = 0.75f,
		},
		"Flesher" or "FlesherRoss" => new()
		{
			Idle = new( V + "Flesher/idle", 4, 6 ),
			Search = new( V + "Flesher/searching", 2, 5 ),
			Hunt = new( V + "Flesher/scream", 2, 3 ),
			Spot = V + "Flesher/spotted",
			Hears = V + "Flesher/seen_turn",
			StartHunt = V + "Flesher/scream",
			AmbientMusic = "NPC_generic_darkencounter3", AmbientVolume = 0.55f,
			HuntMusic = "NPC_flesher_attacks", HuntVolume = 0.65f,
		},
		"Puppet" => new()
		{
			Idle = new( V + "Puppet/idle", 4, 8 ),
			Search = new( V + "Puppet/search", 3, 7 ),
			Hunt = new( V + "Puppet/hunt", 2, 4 ),
			Spot = V + "Puppet/alert",
			Hears = V + "Puppet/investigate_start",
			InvestigateOver = V + "Puppet/search_start",
			StartHunt = V + "Puppet/alert",
			Lose = V + "Puppet/lose",
			Kill = "NPC_Creatures/Foley/InWorld/CoralPuppet_01/kill_player",
			AmbientMusic = "NPC_generic_darkencounter4", AmbientVolume = 0.45f,
			AlertMusic = "NPC_generic_darkencounter2", AlertVolume = 0.525f,
			HuntMusic = "NPC_CoralPuppet_Attack", HuntVolume = 0.75f,
		},
		"InfectedRobot" => new()
		{
			Idle = new( V + "Construct/idle_chatter", 4, 14 ),
			Search = new( V + "Construct/investigate", 4, 8 ),
			Hunt = new( V + "Construct/aggression", 4, 6 ),
			Spot = V + "Construct/hear",
			Hears = V + "Construct/hear",
			InvestigateOver = V + "Construct/idle_chatter",
			StartHunt = V + "Construct/aggression",
			AmbientMusic = "NPC_Construct_Ambience", AmbientVolume = 0.55f,
			AlertMusic = "NPC_Construct_Stalk", AlertVolume = 0.75f,
			HuntMusic = "NPC_Construct_Attack", HuntVolume = 0.75f,
		},
		// No script for this one here: music only, by its file names.
		"ConstructCrawler" => new()
		{
			AlertMusic = "NPC_crawler_stalk", AlertVolume = 0.55f,
			HuntMusic = "NPC_crawler_attack", HuntVolume = 0.55f,
		},
		_ => null,
	};
}

/// <summary>Follows what a creature's brain is doing and gives it the matching voice, music and loop sounds.</summary>
public sealed class SomaVoice : Component
{
	const string Construct = "NPC_Creatures/Foley/Underwater/Construct_Worker/";

	[Property] public string Creature { get; set; }

	SomaSoundSet set;
	SomaBarkMachine bark;
	SomaHunter hunter;
	SomaRemade remade;
	SomaSwimBot swim;
	SomaHunter.Mode mode;
	SomaRemade.Mode remadeMode;
	int stage;
	bool hasNpc, started, seen;
	TimeUntil sightingReady;
	SoundHandle loop;

	protected override void OnStart()
	{
		set = SomaSoundSet.For( Creature );
		bark = GetComponent<SomaBarkMachine>();
		hunter = GetComponent<SomaHunter>();
		remade = GetComponent<SomaRemade>();
		swim = GetComponent<SomaSwimBot>();
		hasNpc = GetComponent<SomaNpc>().IsValid();

		if ( swim.IsValid() )
		{
			swim.LoopSoundChanged += OnLoop;
			swim.ForceEmitterActive = true;
		}
		if ( hunter.IsValid() ) hunter.Attacked += OnAttacked;
	}

	protected override void OnDisabled() => Quiet();

	protected override void OnDestroy()
	{
		if ( swim.IsValid() ) swim.LoopSoundChanged -= OnLoop;
		if ( hunter.IsValid() ) hunter.Attacked -= OnAttacked;
		Quiet();
	}

	void Quiet()
	{
		SomaMusic.Set( this, null, 0, 0 );
		SomaMusic.CutIfUnwanted();
		bark?.Silence();
		if ( loop.IsValid() ) loop.Stop( 0.5f );
		loop = null;
	}

	protected override void OnUpdate()
	{
		if ( loop.IsValid() ) loop.Position = WorldPosition + Vector3.Up * 40f;

		// A killed NPC keeps its GameObject as a ragdoll: shut it up.
		if ( hasNpc && !GetComponent<SomaNpc>().IsValid() ) { Enabled = false; return; }
		SomaMusic.Tick();
		if ( set == null || !bark.IsValid() ) return;

		if ( remade.IsValid() ) { UpdateRemade(); UpdateSighting(); UpdateAmbience(); }
		else if ( hunter.IsValid() ) UpdateHunter();
	}

	void UpdateRemade()
	{
		if ( started && remade.State == remadeMode && remade.AwakeStage == stage ) return;
		// She gets angry straight out of her sleep.
		if ( started && remadeMode == SomaRemade.Mode.Dormant && remade.State is SomaRemade.Mode.Aggressive or SomaRemade.Mode.Hunt )
			SomaAudio.PlayMusic( $"NPC_robotheadgirl_scare{Game.Random.Int( 1, 5 )}", 0.3f, 0f, loop: false );

		if ( remade.AwakeStage > stage ) SomaAudio.Play2D( "Player/UI/time_glitch", 0.6f + remade.AwakeStage * 0.1f );
		started = true;
		remadeMode = remade.State;
		stage = remade.AwakeStage;

		switch ( remadeMode )
		{
			case SomaRemade.Mode.Idle:
				Bark( default ); // music: see UpdateAmbience
				break;
			case SomaRemade.Mode.Dormant:
				Bark( set.Dormant ); // breathing and giggling, however far she has stirred
				if ( stage > 0 ) Music( set.AlertMusic, set.AlertVolume, SomaMusic.Alert );
				break;
			case SomaRemade.Mode.Aggressive:
				Bark( set.Hunt ); // already a chase: loud screams
				Music( set.HuntMusic, set.HuntVolume, SomaMusic.Hunt );
				break;
			case SomaRemade.Mode.Hunt:
				Bark( set.Hunt );
				Music( set.HuntMusic, set.HuntVolume, SomaMusic.Hunt );
				break;
			default:
				Bark( set.Search );
				Music( set.AlertMusic, set.AlertVolume, SomaMusic.Alert );
				break;
		}
	}

	/// <summary>A sting when she comes into view, not repeated while the player keeps glancing back.</summary>
	void UpdateSighting()
	{
		var visible = remade.Shown && remade.PlayerCanSeeMe();
		if ( visible && !seen && sightingReady )
		{
			SomaAudio.PlayMusic( $"NPC_robotheadgirl_sighting{Game.Random.Int( 1, 5 )}", 0.3f, 0f, loop: false );
			sightingReady = 10f;
		}
		seen = visible;
	}

	/// <summary>Her ambient track, while she is asleep or gone and the player is somewhere near.</summary>
	void UpdateAmbience()
	{
		var quiet = remade.State == SomaRemade.Mode.Idle || remade.State == SomaRemade.Mode.Dormant && remade.AwakeStage == 0;
		if ( !quiet ) return;

		var near = Scene.Camera.IsValid() && (Scene.Camera.WorldPosition - WorldPosition).Length < 40f * SomaEntity.Metre;
		Music( near ? set.AmbientMusic : null, set.AmbientVolume, SomaMusic.Ambient );
	}

	void UpdateHunter()
	{
		// Ambient music only while the creature is close enough to matter.
		if ( hunter.State == SomaHunter.Mode.Wander && set.AmbientMusic != null )
		{
			var near = Scene.Camera.IsValid() && (Scene.Camera.WorldPosition - WorldPosition).Length < 20f * SomaEntity.Metre;
			Music( near ? set.AmbientMusic : null, set.AmbientVolume, SomaMusic.Ambient );
		}

		if ( started && hunter.State == mode ) return;
		var previous = mode;
		mode = hunter.State;

		switch ( mode )
		{
			case SomaHunter.Mode.Wander:
				Bark( set.Idle );
				if ( set.AmbientMusic == null ) Music( null, 0, 0 );
				if ( started ) Say( previous == SomaHunter.Mode.Search ? set.Lose ?? set.InvestigateOver : set.InvestigateOver, 1 );
				break;
			case SomaHunter.Mode.Investigate:
				Bark( set.Search );
				Music( set.AlertMusic, set.AlertVolume, SomaMusic.Alert );
				Say( set.Hears, 2 );
				break;
			case SomaHunter.Mode.Spotted:
				Bark( set.Search );
				Music( set.AlertMusic, set.AlertVolume, SomaMusic.Alert );
				Say( set.Spot, 3 );
				break;
			case SomaHunter.Mode.Hunt:
				Bark( set.Hunt );
				Music( set.HuntMusic, set.HuntVolume, SomaMusic.Hunt );
				Say( set.StartHunt, 4 );
				break;
			case SomaHunter.Mode.Search:
				Bark( set.Search );
				Music( set.AlertMusic, set.AlertVolume, SomaMusic.Alert );
				break;
			case SomaHunter.Mode.Follow:
				Bark( set.Idle );
				break;
		}

		started = true;
	}

	SomaBarkMachine Barks => bark.IsValid() ? bark : bark = GetComponent<SomaBarkMachine>();

	/// <summary>The creatures with their own <see cref="SomaBrain"/> call these three themselves.</summary>
	internal void Bark( SomaBark b ) => Barks?.SetBark( b );

	internal void Say( string subject, int prio )
	{
		if ( !string.IsNullOrEmpty( subject ) ) Barks?.PlayVoice( subject, prio );
	}

	internal void Music( string track, float volume, int priority ) => SomaMusic.Set( this, track, volume, priority );

	void OnAttacked( GameObject victim )
	{
		var health = victim.IsValid() ? victim.GetComponent<Component.IDamageable>() : null;
		// Raised before the damage lands, so check whether this hit finishes them.
		if ( set?.Kill != null && victim.GetComponent<PlayerController>().IsValid() && health != null && hunter.Profile != null && health.Health <= hunter.Profile.AttackDamage )
			SomaAudio.Play2D( set.Kill );
	}

	/// <summary>Construct worker loops: 0 idle, 1 moving, -1 none.</summary>
	void OnLoop( int state )
	{
		var was = loop.IsValid();
		if ( was ) loop.Stop( 0.4f );
		loop = null;

		var position = WorldPosition + Vector3.Up * 40f;
		if ( state < 0 ) return;
		if ( was ) SomaAudio.PlayAt( Construct + (state == 1 ? "start" : "stop"), position, range: 20f );
		loop = SomaAudio.PlayAt( Construct + (state == 1 ? "loop" : "idle"), position, loop: true, range: 20f );
	}
}
