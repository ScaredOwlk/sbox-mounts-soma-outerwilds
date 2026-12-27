using System;
using System.Collections.Concurrent;

namespace Soma;

/// <summary>
/// A mounting implementation for Frictional Games' SOMA (HPL3).
/// Registers entities (.ent) as models, character entities as NPC prefabs, and loose
/// static objects (.dae) as models, and maps (.hpm) as scenes.
/// </summary>
public sealed class SomaMount : BaseGameMount
{
	public override string Ident => "soma";
	public override string Title => "SOMA";

	const long AppId = 282140;

	public override long? SteamAppId => AppId;

	/// <summary>Also expose static_objects/*.dae as spawnable models.</summary>
	public const bool IncludeStaticObjects = true;

	internal BaseFileSystem FileSystem { get; private set; }
	internal SomaMaterials Materials { get; }

	// HPL3 resolves most resources by bare file name, so index every file that way too.
	readonly HashSet<string> _files = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> _byName = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, SomaEntity> _entities = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, Lazy<Model>> _models = new( StringComparer.OrdinalIgnoreCase );

	public SomaMount()
	{
		Materials = new SomaMaterials( this );
	}

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) )
			return;

		FileSystem = context.GetFileSystem( AppId );
		IsInstalled = FileSystem is not null && FileSystem.DirectoryExists( "entities" );
	}

	protected override Task Mount( MountContext context )
	{
		Shutdown();

		var entityFiles = new List<string>();
		var staticFiles = new List<string>();
		var mapFiles = new List<string>();

		foreach ( var file in FileSystem.FindFile( "", "*", true ) )
		{
			var rel = file.Replace( '\\', '/' ).TrimStart( '/' );
			_files.Add( rel );
			_byName.TryAdd( System.IO.Path.GetFileName( rel ), rel );

			if ( rel.StartsWith( "entities/", StringComparison.OrdinalIgnoreCase ) && rel.EndsWith( ".ent", StringComparison.OrdinalIgnoreCase ) )
				entityFiles.Add( rel );
			else if ( IncludeStaticObjects && rel.StartsWith( "static_objects/", StringComparison.OrdinalIgnoreCase ) && rel.EndsWith( ".dae", StringComparison.OrdinalIgnoreCase ) )
				staticFiles.Add( rel );
			else if ( rel.StartsWith( "maps/", StringComparison.OrdinalIgnoreCase ) && rel.EndsWith( ".hpm", StringComparison.OrdinalIgnoreCase ) )
				mapFiles.Add( rel );
		}

		int models = 0, npcs = 0;

		foreach ( var rel in entityFiles )
		{
			SomaEntity ent;
			try
			{
				using var stream = FileSystem.OpenRead( rel );
				ent = SomaEntity.Parse( rel, stream );
			}
			catch ( Exception e )
			{
				Log.Warning( $"[SOMA] Couldn't read {rel}: {e.Message}" );
				continue;
			}

			// Only register entities whose mesh we can convert (Collada).
			ent.ResolvedMesh = ResolveMesh( ent.MeshFile );
			if ( ent.ResolvedMesh is null )
				continue;

			_entities[rel] = ent;
			context.Add( ResourceType.Model, rel, new SomaModelLoader( rel ) );
			models++;

			if ( ent.LooksLikeNpc )
			{
				// The Worker has two voice sets, so it gets two spawnable copies. The plain path is the Upsilon one.
				var loader = ent.IsWorker ? new SomaVariantPrefabLoader( rel, SomaWorkerVoices.Upsilon ) : (ResourceLoader<SomaMount>)new SomaNpcPrefabLoader( rel );
				loader.Tags.Add( "npc" );
				context.Add( ResourceType.PrefabFile, PrefabPath( rel ), loader );
				npcs++;

				if ( ent.IsWorker )
				{
					var curie = new SomaVariantPrefabLoader( rel, SomaWorkerVoices.Curie );
					curie.Tags.Add( "npc" );
					context.Add( ResourceType.PrefabFile, ChangeExtension( rel, "_curie.prefab" ), curie );
					npcs++;
				}
			}
		}

		foreach ( var rel in staticFiles )
		{
			_entities[rel] = SomaEntity.FromMesh( rel );
			context.Add( ResourceType.Model, rel, new SomaModelLoader( rel ) );
			models++;
		}

		foreach ( var rel in mapFiles )
			context.Add( ResourceType.Scene, rel, new Maps.SomaMapLoader( rel ) );

		RegisterWeapons( context );

		Log.Info( "[SOMA] code build 2026-12-27 (swimmers: Leviathan, Worker x2 voices, Kate; scene-range clip trim; worker unit fix)" );
		Log.Info( $"[SOMA] Indexing on thread {Environment.CurrentManagedThreadId}" );
		Log.Info( $"[SOMA] Registered {models} models and {npcs} NPC prefabs and {mapFiles.Count} maps." );
		SomaAudio.Attach( this );
		SomaLooseVoice.Attach( this );
		IsMounted = true;
		return Task.CompletedTask;
	}

	void RegisterWeapons( MountContext context )
	{
		// Mount() runs on a worker thread now. If the weapon code needs the main thread (or throws for any other reason)
		// that must not take the whole mount down with it.
		try { SomaWeapons.RegisterPrefabs( this, context ); }
		catch ( Exception e ) { Log.Warning( e, $"[SOMA] Weapons weren't registered: {e.Message}" ); }
	}

	internal void AddWeaponPrefab( MountContext context, string virtualPath, Func<PrefabFile> build )
	{
		var loader = new SomaDynamicPrefabLoader( virtualPath, build );
		loader.Tags.Add( "weapon" );
		context.Add( ResourceType.PrefabFile, virtualPath, loader );
	}

	protected override void Shutdown()
	{
		_files.Clear();
		_byName.Clear();
		_entities.Clear();
		_models.Clear();
		Materials.Clear();
		SomaAudio.Detach();
		SomaLooseVoice.Detach();
	}

	/// <summary>The mount:// path the engine gives a model registered at <paramref name="rel"/>.</summary>
	internal string ModelUrl( string rel ) => $"mount://{Ident}/{rel}.vmdl";

	internal static string PrefabPath( string rel ) => ChangeExtension( rel, ".prefab" );

	internal SomaEntity GetEntity( string rel ) => _entities.TryGetValue( rel, out var e ) ? e : null;

	/// <summary>Build (once) the s&amp;box model for a registered source path.</summary>
	internal Model GetModel( string rel )
	{
		var lazy = _models.GetOrAdd( rel, key => new Lazy<Model>( () =>
		{
			var ent = GetEntity( key ) ?? throw new FileNotFoundException( key );
			return SomaModelConverter.Build( this, ent );
		} ) );
		return lazy.Value;
	}

	/// <summary>Voice files in a folder (anywhere in the install) whose file name starts with a prefix.</summary>
	internal IEnumerable<string> FindVoiceFiles( string folder, string prefix )
	{
		var marker = "/" + folder.Trim( '/' ) + "/";
		return _files
			.Where( f => f.EndsWith( ".ogg", StringComparison.OrdinalIgnoreCase ) && ("/" + f).Contains( marker, StringComparison.OrdinalIgnoreCase )
				&& System.IO.Path.GetFileName( f ).StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
			.OrderBy( f => f, StringComparer.OrdinalIgnoreCase );
	}

	internal Stream Open( string rel ) => FileSystem.OpenRead( rel );

	internal byte[] ReadBytes( string rel ) => FileSystem.ReadAllBytes( rel ).ToArray();

	/// <summary>
	/// Resolve an HPL resource reference (a game-relative path or a bare file name) to a game-relative path.
	/// </summary>
	internal string Resolve( string reference )
	{
		if ( string.IsNullOrWhiteSpace( reference ) )
			return null;

		var norm = reference.Replace( '\\', '/' ).TrimStart( '/' );
		if ( _files.Contains( norm ) )
			return norm;

		return _byName.TryGetValue( System.IO.Path.GetFileName( norm ), out var rel ) ? rel : null;
	}

	/// <summary>
	/// Entity meshes are mostly .dae (with a generated .msh cache) and some .fbx.
	/// We read Collada, so look for a same-stem .dae when the entity points elsewhere.
	/// </summary>
	internal string ResolveMesh( string reference )
	{
		if ( string.IsNullOrWhiteSpace( reference ) )
			return null;

		return reference.EndsWith( ".dae", StringComparison.OrdinalIgnoreCase )
			? Resolve( reference )
			: Resolve( ChangeExtension( reference, ".dae" ) );
	}

	/// <summary>Animation sources are .dae_anim (Collada) or .fbx; we read Collada only.</summary>
	internal string ResolveAnimation( string reference )
	{
		if ( string.IsNullOrWhiteSpace( reference ) )
			return null;

		if ( reference.EndsWith( ".dae_anim", StringComparison.OrdinalIgnoreCase ) || reference.EndsWith( ".dae", StringComparison.OrdinalIgnoreCase ) )
			return Resolve( reference );

		return Resolve( ChangeExtension( reference, ".dae_anim" ) );
	}

	internal static string ChangeExtension( string path, string ext )
	{
		path = path.Replace( '\\', '/' );
		var dot = path.LastIndexOf( '.' );
		var slash = path.LastIndexOf( '/' );
		return (dot > slash ? path[..dot] : path) + ext;
	}
}
