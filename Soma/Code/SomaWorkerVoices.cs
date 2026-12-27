using System;

namespace Soma;

/// <summary>
/// The infected Worker has two voices and, unlike every other creature, they are loose .ogg files under
/// lang/eng/voices rather than FMOD events. Each voice set gets its own spawnable copy of the Worker.
/// </summary>
static class SomaWorkerVoices
{
	public const string Upsilon = "upsilon";
	public const string Curie = "curie";

	/// <summary>The folder under lang/eng/voices, and the file name pattern with {0} for the subject.</summary>
	public static (string Folder, string Prefix) Get( string variant ) => variant switch
	{
		Curie => ("02_01_ms_curie_outside", "AgentBark_attack_{0}_"),
		_ => ("01_03_upsilon_outside", "robottalk_scavenge_{0}_"),
	};

	public static string LabelOf( string variant ) => variant == Curie ? "Curie voice" : "Upsilon voice";
}

/// <summary>Plays loose .ogg voice files by folder and name prefix, positioned like the FMOD voices.</summary>
static class SomaLooseVoice
{
	static SomaMount host;
	static readonly Dictionary<string, string[]> found = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, SoundFile> loaded = new( StringComparer.OrdinalIgnoreCase );
	static readonly Dictionary<string, int> lastPick = new( StringComparer.OrdinalIgnoreCase );
	static readonly HashSet<string> reported = new( StringComparer.OrdinalIgnoreCase );

	static readonly Curve Falloff = new( new Curve.Frame( 0f, 1f ), new Curve.Frame( 0.1f, 1f ),
		new Curve.Frame( 0.35f, 0.6f ), new Curve.Frame( 0.7f, 0.22f ), new Curve.Frame( 1f, 0f ) );

	internal static void Attach( SomaMount mount )
	{
		Detach();
		host = mount;
	}

	internal static void Detach()
	{
		host = null;
		found.Clear();
		loaded.Clear();
		lastPick.Clear();
		reported.Clear();
	}

	/// <summary>Play one of the files in <paramref name="folder"/> whose name starts with <paramref name="prefix"/>.</summary>
	public static SoundHandle PlayAt( string folder, string prefix, Vector3 position, float volume = 1f, float range = 20f )
	{
		if ( host == null ) return null;

		try
		{
			var key = folder + "|" + prefix;
			if ( !found.TryGetValue( key, out var files ) )
			{
				files = host.FindVoiceFiles( folder, prefix ).ToArray();
				found[key] = files;
				if ( files.Length == 0 ) Report( key, "no voice files with that name" );
				else Log.Info( $"[SOMA AUDIO] {folder} / {prefix}: {files.Length} files" );
			}
			if ( files.Length == 0 ) return null;

			var index = Game.Random.Int( 0, files.Length - 1 );
			if ( files.Length > 1 && lastPick.TryGetValue( key, out var last ) && last == index ) index = (index + 1) % files.Length;
			lastPick[key] = index;

			var path = files[index];
			if ( !loaded.TryGetValue( path, out var file ) )
			{
				var bytes = host.ReadBytes( path );
				try { file = SoundFile.FromOgg( $"soma_audio/voice/{System.IO.Path.GetFileNameWithoutExtension( path )}.vsnd", bytes, new SoundFile.LoadOptions { Loop = false } ); }
				catch ( Exception e ) { Report( path, e.Message ); file = null; }
				loaded[path] = file;
			}
			if ( file == null ) return null;

			var handle = Sound.PlayFile( file, volume );
			if ( !handle.IsValid() ) return null;

			handle.Position = position;
			handle.Distance = range * 1.2f * SomaEntity.Metre;
			handle.Falloff = Falloff;
			return handle;
		}
		catch ( Exception e )
		{
			Report( folder + "/" + prefix, e.Message );
			return null;
		}
	}

	static void Report( string what, string why )
	{
		if ( reported.Add( what ) ) Log.Warning( $"[SOMA AUDIO] {what}: {why}" );
	}
}

/// <summary>Builds a spawnable copy of a SOMA character with a particular variant (the Worker's voice set).</summary>
sealed class SomaVariantPrefabLoader( string source, string variant ) : ResourceLoader<SomaMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var ent = Host.GetEntity( source );
		if ( ent is null ) return null;

		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			SomaNpcFactory.Create( Host.GetModel( source ), ent, variant );
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
