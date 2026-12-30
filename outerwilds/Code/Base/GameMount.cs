using System.Buffers.Binary;
using Kind = Unity.ResourceIndex.Kind;

namespace Unity;

public abstract class GameMount : BaseGameMount
{
	protected abstract string DataFolder { get; }

	BaseFileSystem files;
	internal UnityData Data { get; private set; }
	readonly Dictionary<ObjectRef, ResourceLoader> resources = [];
	internal readonly HashSet<ObjectRef> Markers = [];

	// Some games keep a small stand-in for an asset in the scene, and the real one in a bundle under a related name.
	readonly Dictionary<string, ObjectRef> realTextures = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<ObjectRef, string> standIns = [];
	readonly Dictionary<(ObjectRef, ObjectRef), Texture> blended = [];
	readonly Dictionary<(string, ObjectRef, float, float), Texture> derived = [];

	/// <summary>The meshes in bundles, by the path of the asset.</summary>
	internal readonly Dictionary<string, ObjectRef> StreamedMeshes = new( StringComparer.OrdinalIgnoreCase );
	Lazy<Dictionary<ObjectRef, string>> shaders;

	protected override void Initialize( InitializeContext context )
	{
		files = SteamAppId is long id ? context.GetFileSystem( id ) : null;
		IsInstalled = files?.FileExists( $"{DataFolder}/globalgamemanagers" ) == true;
	}

	protected override void Shutdown()
	{
		Data?.Dispose();
		Data = null;
		shaders = null;
		resources.Clear();
		Markers.Clear();
		realTextures.Clear();
		standIns.Clear();
		blended.Clear();
		derived.Clear();
		StreamedMeshes.Clear();
		MeshTable.Clear();
	}

	protected override Task Mount( MountContext context )
	{
		Data = new( files.CreateSubSystem( DataFolder ) );
		shaders = new( ReadShaders );
		var index = ResourceIndex.Get( this, BundleFiles( files ).ToArray() );
		ObjectRef Asset( ResourceIndex.Entry item ) => new( Data.File( item.File ), item.Id );

		var used = new HashSet<string>( index.Count, StringComparer.OrdinalIgnoreCase );
		resources.EnsureCapacity( index.Count );
		foreach ( var entry in index )
		{
			var asset = Asset( entry );
			if ( entry.Alias >= 0 )
			{
				var original = ModelFor( Asset( index[entry.Alias] ) );
				resources[asset] = original;
				OnModel( context, asset, entry.Name, entry.Parent, original );
				continue;
			}

			var name = entry.Name;
			if ( entry.Kind == Kind.Texture )
			{
				if ( name.StartsWith( StandInPrefix, StringComparison.OrdinalIgnoreCase ) ) standIns[asset] = name[StandInPrefix.Length..];
				else realTextures.TryAdd( name, asset );
			}
			(ResourceType type, string folder, ResourceLoader loader) = entry.Kind switch
			{
				Kind.Texture => (ResourceType.Texture, "textures", (ResourceLoader)new TextureLoader( asset )),
				Kind.Material => (ResourceType.Material, "materials", new MaterialLoader( asset )),
				Kind.Sound => (ResourceType.Sound, "sounds", new SoundLoader( asset )),
				Kind.Scene => (ResourceType.Scene, "maps", new MapLoader( asset.File, MapTitle( name ) )),
				_ => (ResourceType.Model, entry.Kind is Kind.Character or Kind.Rig ? "characters" : "models", new ModelLoader( asset, entry.Kind, entry.Rig < 0 ? default : Asset( index[entry.Rig] ) ))
			};

			string path = $"{folder}/{SafeName( name )}";
			if ( !used.Add( path ) )
			{
				var suffix = $"{path}_{asset.Id}";
				path = suffix;
				for ( int n = 2; !used.Add( path ); n++ ) path = $"{suffix}_{n}";
			}
			context.Add( type, path, loader );
			if ( type == ResourceType.Material && IsMarker( name ) ) Markers.Add( asset );
			resources[asset] = loader;
			if ( loader is ModelLoader model ) OnModel( context, asset, name, entry.Parent, model );
		}

		AddExtras( context );
		OnMounted();
		IsMounted = true;
		return Task.CompletedTask;
	}

	static string SafeName( string name )
	{
		name = name.Trim();
		if ( name.EndsWith( ".prefab", StringComparison.OrdinalIgnoreCase ) ) name = Path.GetFileNameWithoutExtension( name );
		if ( name.Length == 0 ) return "unnamed";
		char[] chars = null;
		for ( int i = 0; i < name.Length; i++ )
			if ( !char.IsLetterOrDigit( name[i] ) && !" _-.()+".Contains( name[i] ) )
				(chars ??= name.ToCharArray())[i] = '_';
		return chars is null ? name : new( chars );
	}

	Dictionary<ObjectRef, string> ReadShaders()
	{
		var mapper = Data.File( "globalgamemanagers" ).All( ClassId.ScriptMapper ).FirstOrDefault();
		if ( mapper.IsNull ) return [];
		// Unity 2019 stores each shader's name before it, later versions after it.
		return TryReadShaders( mapper.Open(), true ) ?? TryReadShaders( mapper.Open(), false ) ?? [];
	}

	/// <summary>The names of the shaders, or nothing if they aren't laid out that way.</summary>
	static Dictionary<ObjectRef, string> TryReadShaders( ObjectReader reader, bool nameFirst )
	{
		try
		{
			var result = new Dictionary<ObjectRef, string>();
			for ( int i = reader.Count( 16 ); i > 0; i-- )
			{
				var name = nameFirst ? reader.String() : null;
				var shader = reader.Reference();
				name ??= reader.String();
				if ( name.Length == 0 || name.Any( c => c < ' ' || c > '~' ) ) return null;
				if ( !shader.IsNull ) result[shader] = name;
			}
			return result;
		}
		catch ( Exception )
		{
			return null;
		}
	}

	internal string PathOf( ObjectRef asset ) => resources.GetValueOrDefault( asset )?.Path;
	internal ModelLoader ModelFor( ObjectRef obj ) => resources.GetValueOrDefault( obj ) as ModelLoader;
	internal string ShaderName( ObjectRef shader ) => shaders.Value.GetValueOrDefault( shader, "" );
	internal Texture LoadTexture( ObjectRef texture ) => PathOf( Upgrade( texture ) ) is { } path ? Texture.Load( path ) : null;

	/// <summary>What a stand-in texture's name starts with, for the games that have them.</summary>
	internal virtual string StandInPrefix => "LOD_";

	/// <summary>The real texture for a stand-in, if the game has it. Anything else is returned as it is.</summary>
	internal ObjectRef Upgrade( ObjectRef texture ) => standIns.TryGetValue( texture, out var name ) && realTextures.TryGetValue( name, out var real ) ? real : texture;

	/// <summary>The name of a texture, which for a stand-in includes what marks it as one.</summary>
	internal string TextureName( ObjectRef texture ) => texture.IsNull ? "" : texture.Open().String();

	/// <summary>A texture rebuilt from another one, which is only done once. The real texture is used if there is one.</summary>
	internal Texture Derived( string kind, ObjectRef source, float x, float y, Func<UnityData, ObjectRef, Texture> make )
	{
		var key = (kind, Upgrade( source ), x, y);
		lock ( derived )
		{
			if ( derived.TryGetValue( key, out var texture ) ) return texture;
			try
			{
				texture = make( Data, key.Item2 );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Couldn't build a {kind} map: {e.Message}" );
			}
			return derived[key] = texture;
		}
	}

	/// <summary>Two textures of the same layout multiplied together. They are blended once, for every material that wants them.</summary>
	internal Texture Blend( ObjectRef diffuse, ObjectRef tint )
	{
		var key = (Upgrade( diffuse ), Upgrade( tint ));
		lock ( blended )
		{
			if ( !blended.TryGetValue( key, out var texture ) ) blended[key] = texture = TintBlend.Create( Data, key.Item1, key.Item2 );
			return texture;
		}
	}

	/// <summary>Reads the assets of a bundle's container, so scenes that ask for a mesh by name can find it.</summary>
	internal void RegisterMeshes( string bundleFile )
	{
		foreach ( var bundle in Data.File( bundleFile ).All( ClassId.AssetBundle ) )
		{
			var reader = bundle.Open();
			var name = reader.String();
			reader.SkipArray( 12 ); // preload table
			for ( int i = reader.Count( 24 ); i > 0; i-- )
			{
				var path = reader.String();
				reader.Skip( 8 ); // preload range
				var asset = reader.Reference();
				if ( asset.Class == ClassId.Mesh ) StreamedMeshes[path] = asset;
			}
		}
	}

	/// <summary>The mesh names of each bundle, in the order that handles count them.</summary>
	internal readonly Dictionary<string, string[]> MeshTable = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// The mesh that a streaming handle on this object stands for. A handle holds the name of a bundle and a number, which
	/// the game's table turns into the path of a mesh.
	/// </summary>
	internal ObjectRef StreamedMesh( SceneNode node )
	{
		if ( MeshTable.Count == 0 ) return default;
		foreach ( var component in node.Components )
		{
			if ( component.Class != ClassId.MonoBehaviour ) continue;
			if ( HandleName( component ) is { } name && StreamedMeshes.TryGetValue( name, out var mesh ) ) return mesh;
		}
		return default;
	}

	/// <summary>The path of a handle's mesh. The bundle's name is looked for, as it is what tells a handle from other scripts.</summary>
	string HandleName( ObjectRef handle )
	{
		var data = handle.Open().RemainingData;
		for ( int i = 0; i + 8 <= data.Length; i += 4 )
		{
			int length = BinaryPrimitives.ReadInt32LittleEndian( data[i..] );
			if ( length < 8 || length > 120 || i + 4 + length > data.Length ) continue;
			var text = data.Slice( i + 4, length );
			if ( text.IndexOf( (byte)'/' ) < 0 || !MeshTable.TryGetValue( System.Text.Encoding.ASCII.GetString( text ), out var names ) ) continue;
			int after = i + 4 + ((length + 3) & ~3);
			if ( after + 4 > data.Length ) return null;
			int index = BinaryPrimitives.ReadInt32LittleEndian( data[after..] );
			return (uint)index < (uint)names.Length ? names[index] : null;
		}
		return null;
	}
	internal Material LoadMaterial( ObjectRef material ) => PathOf( material ) is { } path ? Material.Load( path ) : null;
	internal virtual IEnumerable<string> BundleFiles( BaseFileSystem files ) => [];
	internal virtual bool IsModel( string name ) => true;
	internal virtual bool IsMap( string scene ) => true;
	internal virtual string MapTitle( string scene ) => scene;
	internal virtual void OnModel( MountContext context, ObjectRef obj, string name, string parent, ModelLoader loader ) { }
	/// <summary>Empty objects to keep as bones.</summary>
	internal virtual bool IsAttachPoint( string name ) => false;

	/// <summary>Whether an object is left out of a character's model, because it is made to move by itself.</summary>
	internal virtual bool IsHeldProp( SceneNode node ) => false;

	/// <summary>Called for every animation that goes into a model.</summary>
	internal virtual void OnAnimation( string name, AnimationData clip ) { }

	/// <summary>The sound an event means: the clip it points at, or else one with the name it gives.</summary>
	/// <summary>For a game to list things of its own.</summary>
	internal virtual void AddExtras( MountContext context ) { }

	/// <summary>A texture by its name, if the game has one.</summary>
	internal ObjectRef TextureNamed( string name ) => realTextures.GetValueOrDefault( name );

	/// <summary>Puts something that works where a level has a still copy of it. Returns whether it did.</summary>
	internal virtual bool PlaceEntity( SceneNode node ) => false;

	/// <summary>Objects that are left out wherever they turn up, along with what hangs from them.</summary>
	internal virtual bool IsUnwanted( SceneNode node ) => false;

	/// <summary>Whether the lights that Unity would bake are still wanted as lamps.</summary>
	internal virtual bool LightsAreLive => false;

	/// <summary>Called once everything is listed.</summary>
	internal virtual void OnMounted() { }

	/// <summary>
	/// The sound with a name, ignoring case, spaces and punctuation. Some clips carry more after their name, so failing an exact
	/// match the shortest one that starts with it will do, as long as a number doesn't carry on.
	/// </summary>
	internal string FindSound( string name )
	{
		static string Plain( string text ) => new( text.Where( char.IsLetterOrDigit ).Select( char.ToLowerInvariant ).ToArray() );
		var wanted = Plain( name );
		var sounds = resources.Values.OfType<SoundLoader>()
			.Select( s => (s.Path, Name: Plain( System.IO.Path.GetFileNameWithoutExtension( s.Path ) )) ).ToList();
		return sounds.FirstOrDefault( s => s.Name == wanted ).Path
			?? sounds.Where( s => s.Name.StartsWith( wanted ) && !(char.IsDigit( wanted[^1] ) && char.IsDigit( s.Name[wanted.Length] )) )
				.OrderBy( s => s.Name.Length ).FirstOrDefault().Path;
	}

	internal IEnumerable<string> SoundPaths => resources.Values.OfType<SoundLoader>().Select( s => s.Path );

	internal string SoundOf( ObjectRef asset, string name )
	{
		if ( asset.Class == ClassId.AudioClip && PathOf( asset ) is { } path ) return path;
		return string.IsNullOrEmpty( name ) ? null : FindSound( name );
	}
	internal virtual IEnumerable<AnimationData> MoreClips( SceneNode character ) => [];
	internal virtual ObjectRef PiecesOf( SceneNode node ) => default;
	internal virtual bool IsPlayerStart( SceneNode node ) => false;
	internal virtual bool IsHidden( int layer ) => false;
	internal virtual bool IsMarker( string material ) => false;
	internal virtual bool GenerateRagdolls => false;
	internal virtual void ConfigureBodies( ModelSource physics, List<PhysicsBodyBuilder> bodies ) { }
	internal virtual bool IsPassable( SceneNode node ) => false;
	internal virtual bool SkipPlacement( string model ) => false;
	internal virtual void ConfigureSky( GameObject sky, RenderSettingsData settings ) { }
	internal virtual string SurfaceName( string material ) => "default";
	internal virtual Material CreateMaterial( string path, MaterialData data ) => StandardMaterial.Create( this, path, data );
}
