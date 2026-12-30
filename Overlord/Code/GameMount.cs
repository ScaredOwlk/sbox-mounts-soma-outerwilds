namespace OverlordMount;

public sealed class OverlordGame : OverlordBaseMount
{
	public override string Ident => "overlord";
	public override string Title => "Overlord";
	protected override long[] AppIds => [11450, 12710];
}

public sealed class Overlord2Game : OverlordBaseMount
{
	public override string Ident => "overlord2";
	public override string Title => "Overlord II";
	protected override long[] AppIds => [12810];
}

public abstract partial class OverlordBaseMount : BaseGameMount
{
	protected abstract long[] AppIds { get; }
	public override long? SteamAppId => AppIds[0];
	public bool Sequel => Ident == "overlord2";

	BaseFileSystem files;
	internal Library Library = new();
	readonly Dictionary<Asset, string> paths = new();
	readonly Dictionary<(Asset, bool), Texture> textures = new();
	readonly Dictionary<Asset, Material> materials = new();
	readonly List<string> maps = new();
	Dictionary<uint, Template> templates;

	protected override void Initialize( InitializeContext context )
	{
		foreach ( var app in AppIds )
		{
			if ( !context.IsAppInstalled( app ) ) continue;
			files = context.GetFileSystem( app );
			IsInstalled = files is not null;
			if ( IsInstalled ) return;
		}
	}

	protected override Task Mount( MountContext context )
	{
		var all = files.FindFile( "/", "*", true ).Select( p => p.Replace( '\\', '/' ).Trim( '/' ) ).ToList();
		foreach ( var file in all )
		{
			var extension = System.IO.Path.GetExtension( file ).ToLowerInvariant();
			if ( extension is ".prp" or ".psp" or ".pvp" or ".rpk" ) Library.Add( file, p => files.OpenRead( p ) );
			else if ( extension == ".omp" ) maps.Add( file );
		}
		foreach ( var error in Library.Errors ) Log.Warning( error );

		AddSounds( context );
		AddEffects( context );

		var models = new List<(Asset Asset, string Path, Role Role)>();
		foreach ( var pack in Library.Packs )
		{
			foreach ( var asset in pack.Assets )
			{
				var type = asset.Kind switch
				{
					AssetKind.Model => ResourceType.Model,
					AssetKind.Material => ResourceType.Material,
					AssetKind.Texture => ResourceType.Texture,
					_ => (ResourceType?)null
				};
				if ( type is null ) continue;
				var path = Unique( $"{Clean( pack.Path )}/{asset.Kind.ToString().ToLowerInvariant()}/{Clean( asset.Name )}_{Clean( asset.Chunk )}" );
				var extension = type == ResourceType.Model ? "vmdl" : type == ResourceType.Material ? "vmat" : "vtex";
				paths[asset] = $"mount://{Ident}/{path}.{extension}";
				ResourceLoader<OverlordBaseMount> loader = asset.Kind switch
				{
					AssetKind.Model => new ModelLoader( asset ),
					AssetKind.Material => new MaterialLoader( asset ),
					_ => new TextureLoader( asset )
				};
				context.Add( type.Value, path, loader );
				if ( asset.Kind == AssetKind.Model && Catalog.RoleOf( asset.Name, asset.Chunk ) is var role && role != Role.Unknown )
					models.Add( (asset, path, role) );
			}
		}

		AddCreatures( context, models );
		foreach ( var colour in new[] { Role.MinionBrown, Role.MinionRed, Role.MinionGreen, Role.MinionBlue } )
			AddPrefab( context, $"gates/netherworld_{colour.ToString()[6..].ToLowerInvariant()}", new NetherworldGatePrefab( colour ), "item" );
		AddPrefab( context, "gates/overlord_gate", new OverlordGatePrefab(), "item" );
		AddPrefab( context, "items/deep_water", new DeepWaterPrefab(), "item" );
		AddPrefab( context, "items/gauntlet", new GauntletPrefab(), "weapon" );

		foreach ( var map in maps )
			context.Add( ResourceType.Scene, $"maps/{Unique( Clean( map ) )}", new MapLoader( map ) );

		IsMounted = Library.Packs.Count > 0;
		return Task.CompletedTask;
	}

	/// <summary>The spawn menu only lists mounted prefabs carrying one of its tags: npc, weapon or item.</summary>
	static void AddPrefab( MountContext context, string path, ResourceLoader<OverlordBaseMount> loader, string tag )
	{
		loader.Tags.Add( tag );
		context.Add( ResourceType.PrefabFile, $"{path}.prefab", loader );
	}

	readonly Dictionary<Asset, string> prefabs = new();

	/// <summary>The creature prefab drawn with this model, if there is one.</summary>
	internal string PrefabFor( Asset model ) => prefabs.GetValueOrDefault( model );

	void AddCreatures( MountContext context, List<(Asset Asset, string Path, Role Role)> models )
	{
		var found = new List<Template>();
		try { found = Templates().Values.Where( t => !string.IsNullOrEmpty( t.Model ) ).ToList(); }
		catch ( Exception e ) { Log.Warning( $"Could not read the object templates: {e.Message}" ); }
		Asset ModelOf( Template t ) => Library.Find( t.Model, t.Asset, AssetKind.Model );

		// The minions and the overlord have fixed paths, so gates can find them.
		foreach ( var role in new[] { Role.MinionBrown, Role.MinionRed, Role.MinionGreen, Role.MinionBlue, Role.Overlord } )
		{
			var title = RoleTitle( role );
			var wanted = role == Role.Overlord ? "Overlord" : $"{role.ToString()[6..]} Minion";
			var template = found.FirstOrDefault( t => t.Name.Equals( wanted, StringComparison.OrdinalIgnoreCase ) && ModelOf( t ) is not null );
			var best = (template is null ? null : ModelOf( template ))
				?? models.Where( m => m.Role == role ).Select( m => m.Asset ).OrderBy( a => Catalog.Rank( a.Name ) ).ThenBy( a => a.Name.Length ).FirstOrDefault();
			AddPrefab( context, RolePath( role ), new CreaturePrefab( best, role, title, template?.Asset ), "npc" );
			if ( best is not null ) prefabs.TryAdd( best, PrefabPath( role ) );
		}

		var candidates = found.Where( t => t.Family == 64 && !Catalog.Hidden( t.Name ) )
			.Select( t => (Asset: ModelOf( t ), t.Name, Template: t.Asset) ).ToList();
		if ( candidates.Count == 0 ) candidates = models.Select( m => (m.Asset, m.Asset.Name, Template: (Asset)null) ).ToList();

		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var titles = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (asset, name, template) in candidates.OrderBy( c => c.Name, StringComparer.OrdinalIgnoreCase ) )
		{
			if ( asset is null || prefabs.ContainsKey( asset ) || !titles.Add( name ) ) continue;
			var role = Catalog.RoleOf( name, asset.Chunk );
			// Every colour of minion and the overlord are covered above.
			if ( role is Role.MinionBrown or Role.MinionRed or Role.MinionGreen or Role.MinionBlue or Role.Overlord ) continue;
			if ( role == Role.Unknown ) role = Role.Enemy;
			var path = $"creatures/{role.ToString().ToLowerInvariant()}/{Clean( name )}";
			for ( int i = 2; !used.Add( path ); i++ ) path = $"creatures/{role.ToString().ToLowerInvariant()}/{Clean( name )}_{i}";
			AddPrefab( context, path, new CreaturePrefab( asset, role, name, template ), "npc" );
			prefabs[asset] = $"mount://{Ident}/{path}.prefab";
		}
	}

	protected override void Shutdown()
	{
		Library = new();
		paths.Clear();
		textures.Clear();
		materials.Clear();
		maps.Clear();
		templates = null;
		normals.Clear();
		flatNormal = white = null;
		prefabs.Clear();
		taken.Clear();
		sounds.Clear();
		minionVoice.Clear();
		actions.Clear();
		effects.Clear();
		links.Clear();
	}

	readonly HashSet<string> taken = new( StringComparer.OrdinalIgnoreCase );

	string Unique( string path )
	{
		var result = path;
		for ( int i = 2; !taken.Add( result ); i++ ) result = $"{path}_{i}";
		return result;
	}

	static string Clean( string text ) => new( text.ToLowerInvariant().Select( c => char.IsAsciiLetterOrDigit( c ) || c == '/' ? c : '_' ).ToArray() );

	internal static string RoleTitle( Role role ) => role == Role.Overlord ? "Overlord" : $"{role.ToString()[6..]} Minion";
	static string RolePath( Role role ) => role == Role.Overlord ? "overlord" : $"minions/{role.ToString()[6..].ToLowerInvariant()}";
	internal string PrefabPath( Role role ) => $"mount://{Ident}/{RolePath( role )}.prefab";
	internal string PathOf( Asset asset ) => asset is not null && paths.TryGetValue( asset, out var path ) ? path : null;
	internal Stream OpenRead( string path ) => files.OpenRead( path );

	internal Dictionary<uint, Template> Templates()
	{
		lock ( maps ) return templates ??= MapData.Templates( Library );
	}

	/// <param name="opaqueRed">Turn the red channel into alpha, for separate cut-out masks.</param>
	internal Texture LoadTexture( Asset asset, Asset mask = null )
	{
		if ( asset is null ) return null;
		lock ( textures )
		{
			var key = (asset, mask is not null);
			if ( textures.TryGetValue( key, out var cached ) ) return cached;
			var data = Formats.Surface.Texture( asset );
			if ( mask is not null )
			{
				var alpha = Formats.Surface.Texture( mask );
				for ( int y = 0; y < data.Height; y++ )
					for ( int x = 0; x < data.Width; x++ )
						data.Rgba[(y * data.Width + x) * 4 + 3] = alpha.Rgba[(y * alpha.Height / data.Height * alpha.Width + x * alpha.Width / data.Width) * 4];
			}
			var name = PathOf( asset ) + (mask is null ? "" : ".masked");
			return textures[key] = Texture.Create( data.Width, data.Height ).WithName( name ).WithData( data.Rgba ).WithMips().Finish();
		}
	}

	Texture flatNormal, white;
	readonly Dictionary<Asset, Texture> normals = new();

	Texture Solid( string name, byte r, byte g, byte b ) => Texture.Create( 4, 4 ).WithName( $"mount://{Ident}/placeholder/{name}.vtex" )
		.WithData( Enumerable.Range( 0, 64 ).Select( i => (i % 4) switch { 0 => r, 1 => g, 2 => b, _ => (byte)255 } ).ToArray() ).Finish();

	Texture LoadNormal( Asset asset )
	{
		var flat = flatNormal ??= Solid( "flat_normal", 128, 128, 255 );
		if ( asset is null ) return flat;
		lock ( textures )
		{
			if ( normals.TryGetValue( asset, out var cached ) ) return cached;
			try
			{
				var data = Formats.Surface.Normals( Formats.Surface.Texture( asset ) );
				return normals[asset] = Texture.Create( data.Width, data.Height ).WithName( PathOf( asset ) + ".normal" ).WithData( data.Rgba ).WithMips().Finish();
			}
			catch ( Exception e )
			{
				Log.Warning( $"Normal map {asset.Name}: {e.Message}" );
				return normals[asset] = flat;
			}
		}
	}

	readonly Dictionary<(Asset, int), Material> ground = new();

	/// <summary>A terrain material from an atlas tile, or from a whole cliff texture when <paramref name="tile"/> is negative.</summary>
	internal Material GroundMaterial( Asset colour, Asset normal, int tile )
	{
		if ( colour is null ) return null;
		lock ( materials )
		{
			if ( ground.TryGetValue( (colour, tile), out var cached ) ) return cached;
			var name = $"{PathOf( colour )}.ground{tile}";
			Texture Make( TextureData data, string suffix ) => Texture.Create( data.Width, data.Height ).WithName( name + suffix ).WithData( data.Rgba ).WithMips().Finish();
			TextureData Cut( Asset asset )
			{
				var data = Formats.Surface.Texture( asset );
				return tile < 0 ? data : GroundSet.Tile( data, tile );
			}

			var material = Material.Create( name + ".vmat", "shaders/complex.shader" );
			var picture = Cut( colour );
			// The alpha of ground pictures is not coverage.
			for ( int i = 3; i < picture.Rgba.Length; i += 4 ) picture.Rgba[i] = 255;
			material.Set( "g_tColor", Make( picture, "" ) );
			Texture bumps = null;
			try { if ( normal is not null ) bumps = Make( Formats.Surface.Normals( Cut( normal ) ), ".normal" ); }
			catch ( Exception e ) { Log.Warning( $"Ground normal map {normal.Name}: {e.Message}" ); }
			material.Set( "g_tNormal", bumps ?? (flatNormal ??= Solid( "flat_normal", 128, 128, 255 )) );
			material.Set( "g_tAmbientOcclusion", white ??= Solid( "white", 255, 255, 255 ) );
			return ground[(colour, tile)] = material;
		}
	}

	/// <summary>A material for a page of blended ground cells.</summary>
	internal Material PageMaterial( string name, TextureData colour, TextureData normal )
	{
		lock ( materials )
		{
			Texture Make( TextureData data, string suffix ) => Texture.Create( data.Width, data.Height ).WithName( name + suffix ).WithData( data.Rgba ).WithMips().Finish();
			var material = Material.Create( name + ".vmat", "shaders/complex.shader" );
			material.Set( "g_tColor", Make( colour, "" ) );
			material.Set( "g_tNormal", normal is null ? flatNormal ??= Solid( "flat_normal", 128, 128, 255 ) : Make( normal, ".normal" ) );
			material.Set( "g_tAmbientOcclusion", white ??= Solid( "white", 255, 255, 255 ) );
			return material;
		}
	}

	internal Material LoadMaterial( Asset asset )
	{
		if ( asset is null ) return null;
		lock ( materials )
		{
			if ( materials.TryGetValue( asset, out var cached ) ) return cached;
			var data = Formats.Surface.Material( asset );
			var material = Material.Create( PathOf( asset ), "shaders/complex.shader" );
			var color = Library.Find( data.Color, asset, AssetKind.Texture );
			if ( color is null ) Log.Warning( $"No colour map for material {asset.Name}" );
			var cutout = data.Blend == 0x7f;
			var blend = data.Blend is 1 or 6;
			if ( cutout ) material.SetFeature( "F_ALPHA_TEST", 1 );
			if ( blend ) material.SetFeature( "F_TRANSLUCENT", 1 );
			var mask = cutout || blend ? Library.Find( data.Mask, asset, AssetKind.Texture ) : null;
			if ( color is not null ) material.Set( "g_tColor", LoadTexture( color, mask ) );
			// Left unbound these show the engine's checkerboard. The games have no occlusion maps at all.
			material.Set( "g_tNormal", LoadNormal( Library.Find( data.Normal, asset, AssetKind.Texture ) ) );
			material.Set( "g_tAmbientOcclusion", white ??= Solid( "white", 255, 255, 255 ) );
			return materials[asset] = material;
		}
	}
}
