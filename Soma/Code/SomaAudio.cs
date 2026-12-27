using System;

namespace Soma;

/// <summary>
/// Plays SOMA's sounds straight from the installed game: FMOD events (banks + project files) and the
/// loose .ogg music.
/// </summary>
public static class SomaAudio
{
	const float M = SomaEntity.Metre;

	/// <summary>Multiplies how far every positional sound carries.</summary>
	const float RangeScale = 1.2f;

	/// <summary>
	/// Voices stay near full volume for the first few metres and fade steadily to nothing at the edge of their range.
	/// The engine's default halves with every doubling of distance, which made them very faint.
	/// </summary>
	static readonly Curve VoiceFalloff = new( new Curve.Frame( 0f, 1f ), new Curve.Frame( 0.1f, 1f ),
		new Curve.Frame( 0.35f, 0.6f ), new Curve.Frame( 0.7f, 0.22f ), new Curve.Frame( 1f, 0f ) );

	static SomaMount host;
	static readonly Dictionary<string, SomaFdp> projects = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, SomaFsb> banks = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, SomaSoundEventDef> bankEvents = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, SoundFile> files = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, int> lastPick = new( StringComparer.OrdinalIgnoreCase );
	static readonly HashSet<string> reported = new( StringComparer.OrdinalIgnoreCase );

	internal static void Attach( SomaMount mount )
	{
		Detach();
		host = mount;
	}

	internal static void Detach()
	{
		host = null;
		projects.Clear();
		banks.Clear();
		bankEvents.Clear();
		files.Clear();
		lastPick.Clear();
		reported.Clear();
		SomaMusic.Reset();
	}

	/// <summary>Play an event at a position. Returns null if it can't be found or decoded.</summary>
	public static SoundHandle PlayAt( string eventName, Vector3 position, float volume = 1f, bool loop = false, float range = 30f, bool voice = false )
	{
		if ( !TryPick( eventName, loop, out var file, out var def ) ) return null;

		// Voices ignore most of the project file's attenuation so they stay audible.
		var handle = Sound.PlayFile( file, volume * (voice ? MathF.Max( def.Volume, 0.9f ) : def.Volume) );
		if ( !handle.IsValid() ) return null;

		handle.Position = position;
		handle.Distance = (def.MaxDistance > 1f ? def.MaxDistance : range) * RangeScale * M;
		if ( voice ) handle.Falloff = VoiceFalloff;
		return handle;
	}

	/// <summary>Play an event without a position (UI and world-wide sounds).</summary>
	public static SoundHandle Play2D( string eventName, float volume = 1f, bool loop = false )
	{
		if ( !TryPick( eventName, loop, out var file, out var def ) ) return null;
		return Flat( Sound.PlayFile( file, volume * def.Volume ) );
	}

	/// <summary>Play a loose .ogg by file name (the music tracks and stingers).</summary>
	public static SoundHandle PlayMusic( string name, float volume, float fadeIn, bool loop = true )
	{
		if ( host == null ) return null;
		if ( !name.EndsWith( ".ogg", StringComparison.OrdinalIgnoreCase ) ) name += ".ogg";

		try
		{
			var key = loop ? name : name + ".once";
			if ( !files.TryGetValue( key, out var file ) )
			{
				var path = host.Resolve( name );
				if ( path == null ) { Report( name, "music file not found" ); return null; }

				var bytes = host.ReadBytes( path );
				try
				{
					file = SoundFile.FromOgg( $"soma_audio/music/{key}.vsnd", bytes, new SoundFile.LoadOptions { Loop = loop } );
				}
				catch ( Exception e )
				{
					// Say what's actually in the file, the engine's message doesn't.
					var head = Convert.ToHexString( bytes, 0, Math.Min( 48, bytes.Length ) );
					Report( name, $"{e.Message} ({path}, {bytes.Length} bytes, starts {head})" );
					files[key] = null;
					return null;
				}
				files[key] = file;
			}
			if ( file == null ) return null;

			return Flat( Sound.PlayFile( file, volume, 1f, 0f, fadeIn ) );
		}
		catch ( Exception e )
		{
			Report( name, e.Message );
			return null;
		}
	}

	/// <summary>Stream a looping track from disk, for the ones the engine can't load whole.</summary>
	internal static MusicPlayer StreamMusic( string name )
	{
		if ( host == null ) return null;
		if ( !name.EndsWith( ".ogg", StringComparison.OrdinalIgnoreCase ) ) name += ".ogg";

		var path = host.Resolve( name );
		if ( path == null ) return null;

		try
		{
			var player = MusicPlayer.Play( host.FileSystem, path );
			player.ListenLocal = true;
			player.Repeat = true;
			Log.Info( $"[SOMA AUDIO] streaming {path}" );
			return player;
		}
		catch ( Exception e )
		{
			Report( "stream:" + name, e.Message );
			return null;
		}
	}

	static SoundHandle Flat( SoundHandle handle )
	{
		if ( !handle.IsValid() ) return null;
		handle.ListenLocal = true;
		handle.Position = Vector3.Forward * 10f;
		handle.SpacialBlend = 0f;
		handle.DistanceAttenuation = false;
		handle.OcclusionEnabled = false;
		return handle;
	}

	static bool TryPick( string eventName, bool loop, out SoundFile file, out SomaSoundEventDef def )
	{
		file = null;
		def = null;
		if ( host == null || string.IsNullOrWhiteSpace( eventName ) ) return false;

		try
		{
			def = Find( eventName );
			if ( def == null ) return false;

			var index = Game.Random.Int( 0, def.Waves.Count - 1 );
			if ( def.Waves.Count > 1 && lastPick.TryGetValue( eventName, out var last ) && last == index )
				index = (index + 1) % def.Waves.Count;
			lastPick[eventName] = index;

			// Once per event, say what it can play, so a wrong sound can be named.
			if ( reported.Add( "list:" + eventName ) )
				Log.Info( $"[SOMA AUDIO] {eventName} plays: {string.Join( ", ", def.Waves.Select( w => System.IO.Path.GetFileName( w.File ) ) )}" );

			file = Load( def.Waves[index], loop );
			return file != null;
		}
		catch ( Exception e )
		{
			Report( eventName, e.Message );
			return false;
		}
	}

	/// <summary>Old takes still sitting in the banks. SOMA's finished game doesn't use them, so neither do we.</summary>
	static bool IsRetired( string file ) =>
		file.Contains( "robothead_idle_cry", StringComparison.OrdinalIgnoreCase ) ||
		file.Contains( "robothead_idle_scream", StringComparison.OrdinalIgnoreCase );

	static SomaSoundEventDef Find( string eventName )
	{
		var def = eventName.StartsWith( "bank:" ) ? FromBank( eventName ) : FromProject( eventName );
		if ( def == null ) return null;

		def.Waves.RemoveAll( w => IsRetired( w.File ) );
		return def.Waves.Count > 0 ? def : null;
	}

	/// <summary>"bank:Name/prefix|prefix": every sample in that bank whose name starts with one of the prefixes.</summary>
	static SomaSoundEventDef FromBank( string spec )
	{
		if ( bankEvents.TryGetValue( spec, out var known ) ) return known;

		var parts = spec[5..].Split( '/' );
		var bank = parts.Length == 2 ? Bank( parts[0] ) : null;
		SomaSoundEventDef def = null;

		if ( bank != null )
		{
			def = new SomaSoundEventDef();
			def.Waves.AddRange( bank.Samples
				.Where( s => parts[1].Split( '|' ).Any( p => s.Name.StartsWith( p, StringComparison.OrdinalIgnoreCase ) ) )
				.Select( s => new SomaWave( s.Name, parts[0] ) ) );
			if ( def.Waves.Count == 0 ) Report( spec, "no samples with that name" );
		}

		return bankEvents[spec] = def;
	}

	static SomaSoundEventDef FromProject( string eventName )
	{
		var name = eventName.Replace( '\\', '/' ).Trim( '/' );
		var slash = name.IndexOf( '/' );
		if ( slash < 0 ) { Report( eventName, "not an event path" ); return null; }

		var project = name[..slash];
		var path = name[(slash + 1)..];

		if ( !projects.TryGetValue( project, out var fdp ) )
		{
			var file = host.Resolve( project + ".fdp" );
			if ( file != null )
			{
				using var stream = host.Open( file );
				fdp = new SomaFdp( stream );
				Log.Info( $"[SOMA] Audio project {project}: {fdp.Events.Count} events" );
			}
			projects[project] = fdp;
		}

		if ( fdp != null && fdp.Events.TryGetValue( path, out var def ) ) return def;

		var guess = Guess( path );
		Report( eventName, guess == null ? "event not found" : "not in the project file, matched by sample name" );
		return guess;
	}

	/// <summary>Fallback for vocalisations: the creature's bank, samples whose names contain the event name.</summary>
	static SomaSoundEventDef Guess( string path )
	{
		var parts = path.Split( '/' );
		if ( parts.Length < 2 || !path.StartsWith( "Vocalisations", StringComparison.OrdinalIgnoreCase ) ) return null;

		var bankName = "NPC_Creatures_Vocalisations_" + parts[^2].Replace( "_", "" );
		var bank = Bank( bankName );
		if ( bank == null ) return null;

		var def = new SomaSoundEventDef();
		def.Waves.AddRange( bank.Samples
			.Where( s => s.Name.Contains( parts[^1], StringComparison.OrdinalIgnoreCase ) )
			.Select( s => new SomaWave( s.Name, bankName ) ) );

		return def.Waves.Count > 0 ? def : null;
	}

	static SomaFsb Bank( string name )
	{
		if ( banks.TryGetValue( name, out var bank ) ) return bank;

		var path = host.Resolve( name + ".fsb" );
		if ( path != null )
		{
			try { bank = new SomaFsb( host.ReadBytes( path ) ); }
			catch ( Exception e ) { Report( name, e.Message ); }
		}
		else Report( name, "bank not found" );

		banks[name] = bank;
		return bank;
	}

	/// <summary>Bank names are cut to 30 characters, so match on whatever part survived.</summary>
	static bool SameSample( string sample, string waveFile )
	{
		var file = System.IO.Path.GetFileName( waveFile );
		if ( sample.Equals( file, StringComparison.OrdinalIgnoreCase ) ) return true;

		var stem = System.IO.Path.GetFileNameWithoutExtension( file );
		if ( System.IO.Path.GetFileNameWithoutExtension( sample ).Equals( stem, StringComparison.OrdinalIgnoreCase ) ) return true;

		return sample.Length >= 29 && file.StartsWith( sample, StringComparison.OrdinalIgnoreCase );
	}

	static SoundFile Load( SomaWave wave, bool loop )
	{
		var key = $"{wave.Bank}/{wave.File}{(loop ? ".loop" : "")}";
		if ( files.TryGetValue( key, out var file ) ) return file;

		var bank = Bank( wave.Bank );
		var sample = bank?.Samples.FirstOrDefault( s => SameSample( s.Name, wave.File ) );
		if ( sample == null )
		{
			if ( bank != null ) Report( key, $"no sample for '{wave.File}' in {wave.Bank}" );
			return files[key] = null;
		}

		var bytes = bank.Decode( sample, out var format );
		var name = $"soma_audio/{wave.Bank}/{bank.Samples.IndexOf( sample )}{(loop ? "_loop" : "")}.vsnd";

		file = format switch
		{
			SomaAudioFormat.Mp3 => SoundFile.FromMp3( name, bytes, new SoundFile.LoadOptions { Loop = loop } ),
			SomaAudioFormat.Ogg => SoundFile.FromOgg( name, bytes, new SoundFile.LoadOptions { Loop = loop } ),
			_ => SoundFile.FromPcm( name, bytes, new SoundFile.PcmOptions { Channels = sample.Channels, Rate = (uint)sample.Rate, Bits = 16, Loop = loop } ),
		};

		return files[key] = file;
	}

	static void Report( string what, string why )
	{
		if ( reported.Add( what ) ) Log.Warning( $"[SOMA AUDIO] {what}: {why}" );
	}
}

/// <summary>
/// SOMA's dynamic music: every creature can ask for a track at some priority, and the most urgent one plays.
/// </summary>
public static class SomaMusic
{
	public const int Ambient = 0, Alert = 1, Hunt = 2;

	record Request( Component Owner, string Track, float Volume, int Priority, float Fade );

	/// <summary>A playing track: loaded whole, or streamed if that failed.</summary>
	sealed class Track
	{
		public SoundHandle Sound;
		public MusicPlayer Stream;
		public float Volume, Level, Fade;

		public bool Finished => Sound != null && (!Sound.IsValid() || Sound.IsStopped);

		public void Cut()
		{
			if ( Sound.IsValid() ) Sound.Stop( 0f );
			Stream?.Stop();
			Stream?.Dispose();
			Stream = null;
			Sound = null;
		}
	}

	static readonly List<Request> requests = [];
	static readonly List<Track> fading = []; // streams on their way out
	static Track playing;
	static string playingTrack;
	static float lastTick;

	/// <summary>Replace whatever this owner was asking for. A null track just withdraws it.</summary>
	public static void Set( Component owner, string track, float volume, int priority, float fade = 3f )
	{
		var wanted = string.IsNullOrEmpty( track ) ? null : new Request( owner, track, volume, priority, fade );
		var removed = requests.RemoveAll( r => !r.Owner.IsValid() || (r.Owner == owner && r != wanted) );
		var added = wanted != null && !requests.Contains( wanted );
		if ( added ) requests.Add( wanted );
		if ( removed > 0 || added || playing?.Finished == true ) Apply();
	}

	/// <summary>Fade streamed tracks in and out. Called every frame by the creatures' voices.</summary>
	internal static void Tick()
	{
		var now = (float)RealTime.Now;
		var delta = Math.Clamp( now - lastTick, 0f, 0.1f );
		lastTick = now;

		if ( playing?.Stream != null )
		{
			playing.Level = MathF.Min( 1f, playing.Level + delta / playing.Fade );
			playing.Stream.Volume = playing.Volume * playing.Level;
		}

		for ( var i = fading.Count - 1; i >= 0; i-- )
		{
			var old = fading[i];
			old.Level -= delta / old.Fade;
			if ( old.Level > 0f ) { old.Stream.Volume = old.Volume * old.Level; continue; }
			old.Cut();
			fading.RemoveAt( i );
		}
	}

	/// <summary>If nothing wants music any more there may be nobody left to fade it, so stop streams now.</summary>
	internal static void CutIfUnwanted()
	{
		if ( requests.Count > 0 ) return;
		foreach ( var old in fading ) old.Cut();
		fading.Clear();
		if ( playing?.Stream != null ) { playing.Cut(); playing = null; playingTrack = null; }
	}

	internal static void Reset()
	{
		requests.Clear();
		foreach ( var old in fading ) old.Cut();
		fading.Clear();
		playing?.Cut();
		playing = null;
		playingTrack = null;
	}

	static void Apply()
	{
		var top = requests.OrderByDescending( r => r.Priority ).FirstOrDefault();

		// A track that failed to load stays empty, so it isn't retried until the choice changes.
		if ( top?.Track == playingTrack && playing?.Finished != true ) return;

		if ( playing?.Stream != null ) fading.Add( playing );
		else if ( playing?.Sound.IsValid() == true ) playing.Sound.Stop( playing.Fade );

		playing = null;
		playingTrack = top?.Track;
		if ( top == null ) return;

		var fade = MathF.Max( top.Fade, 0.1f );
		var sound = SomaAudio.PlayMusic( top.Track, top.Volume, fade );
		playing = new Track { Sound = sound, Volume = top.Volume, Fade = fade };
		if ( sound != null ) return;

		playing.Stream = SomaAudio.StreamMusic( top.Track );
		if ( playing.Stream != null ) playing.Stream.Volume = 0f;
	}
}
