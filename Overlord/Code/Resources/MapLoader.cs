namespace OverlordMount;

/// <summary>Terrain from the map's height grid, then its placed objects.</summary>
internal sealed class MapLoader( string file ) : SceneLoader<OverlordBaseMount>
{
	/// <summary>One grid cell is taken to be one game unit.</summary>
	const float CellSize = 1;
	const int Chunk = 64;

	public override string Title => System.IO.Path.GetFileNameWithoutExtension( file );

	protected override void BuildScene()
	{
		using var source = new Source( Host.OpenRead( file ) );
		var map = MapData.Load( source );

		Lighting( map );

		// The Netherworld Tower is built from models alone; its terrain grid is left over and unused.
		bool terrain = map.Heights.Length > 0 && !file.Contains( "LM0A Netherworld", StringComparison.OrdinalIgnoreCase );
		if ( terrain ) Terrain( map );
		Entities( map );

		// No player start has been decoded yet: spawn in the middle, above the ground.
		int x = map.Width / 2, z = map.Height / 2;
		var start = new V3( x * CellSize, (terrain ? map.Heights[z * map.Width + x] : 0) + 2, z * CellSize );
		if ( !terrain && map.Entities.Count > 0 )
		{
			// Without ground, stand on whichever placed thing is nearest the middle of them all.
			var across = map.Entities.Select( e => e.Position.X ).Order().ElementAt( map.Entities.Count / 2 );
			var along = map.Entities.Select( e => e.Position.Z ).Order().ElementAt( map.Entities.Count / 2 );
			var near = map.Entities.MinBy( e => (e.Position.X - across) * (e.Position.X - across) + (e.Position.Z - along) * (e.Position.Z - along) );
			start = near.Position + new V3( 0, 4, 0 );
		}
		var spawn = new GameObject( true, "Spawn" ) { WorldPosition = ModelLoader.Position( start ) };
		spawn.AddComponent<SpawnPoint>();
		Controls( map, ModelLoader.Position( start ) );
	}

	/// <summary>The game doubles the stored light colours and caps them.</summary>
	static Color LightColour( V3 c ) => new( MathF.Min( c.X * 2, 1 ), MathF.Min( c.Y * 2, 1 ), MathF.Min( c.Z * 2, 1 ) );

	void Lighting( MapData map )
	{
		var preset = MapData.FindEnvironment( Host.Library, map.Environment );
		if ( preset is null )
		{
			Log.Warning( $"{file}: lighting preset {map.Environment} not found, using a plain sun" );
			var plain = new GameObject( true, "Sun" ) { WorldRotation = Rotation.From( 50, 35, 0 ) };
			plain.AddComponent<DirectionalLight>().SkyColor = new Color( 0.4f, 0.45f, 0.55f );
			return;
		}

		// Two directional lights. Only the first casts shadows.
		Directional( "Sun", preset.Light0, preset.Light0Dir, true );
		Directional( "Fill light", preset.Light1, preset.Light1Dir, false );

		new GameObject( true, "Ambient" ).AddComponent<AmbientLight>().Color = LightColour( preset.Ambient );

		if ( preset.FogEnd > preset.FogStart )
		{
			var fog = new GameObject( true, "Fog" ).AddComponent<GradientFog>();
			// Half as thick as the game's, so the maps read clearly: alpha is the most the fog can cover.
			fog.Color = new Color( preset.Fog.X, preset.Fog.Y, preset.Fog.Z, 0.5f );
			fog.StartDistance = preset.FogStart * ModelLoader.Scale;
			fog.EndDistance = preset.FogEnd * ModelLoader.Scale;
			fog.FalloffExponent = 1;
			// Distance fog only: put the height cut-off far above the map.
			fog.Height = 100000;
		}
	}

	static void Directional( string name, V3 colour, V3 direction, bool shadows )
	{
		if ( colour.X <= 0 && colour.Y <= 0 && colour.Z <= 0 ) return;
		var way = ModelLoader.Position( direction );
		if ( way.LengthSquared < 0.001f ) return;
		var light = new GameObject( true, name ) { WorldRotation = Rotation.LookAt( way.Normal ) }.AddComponent<DirectionalLight>();
		light.LightColor = LightColour( colour );
		light.SkyColor = Color.Black;
		light.Shadows = shadows;
	}

	/// <summary>World units one repeat of a ground tile and of a cliff texture covers.</summary>
	const float TileSpan = 4, SideSpan = 8;

	sealed class GroundMesh
	{
		public readonly List<SimpleVertex> Vertices = new();
		public readonly List<int> Indices = new();
		public readonly Dictionary<(int, int), int> Seen = new();
	}

	const int PerPage = GroundSet.PerRow * GroundSet.PerRow;

	static int BlendKey( int p00, int p10, int p01, int p11, int x, int z ) =>
		p00 | p10 << 4 | p01 << 8 | p11 << 12 | (x & 3) << 16 | (z & 3) << 18;

	/// <summary>
	/// Draws a picture for every kind of cell where ground paints meet. Cells that look the same share one.
	/// Cliffs keep hard edges.
	/// </summary>
	(Dictionary<int, int> Cells, List<Material> Pages) Blends( MapData map, GroundSet set )
	{
		var cells = new Dictionary<int, int>();
		var pages = new List<Material>();
		if ( set is null ) return (cells, pages);
		try
		{
			var wanted = new List<(int Key, int P00, int P10, int P01, int P11, int X, int Z)>();
			for ( int z = 0; z < map.Height - 1; z++ )
				for ( int x = 0; x < map.Width - 1; x++ )
				{
					int at = z * map.Width + x;
					int a = GroundSet.Paint( map.Cells, at ), b = GroundSet.Paint( map.Cells, at + 1 );
					int c = GroundSet.Paint( map.Cells, at + map.Width ), d = GroundSet.Paint( map.Cells, at + map.Width + 1 );
					if ( (a == b && a == c && a == d) || a > 15 || b > 15 || c > 15 || d > 15 ) continue;
					int key = BlendKey( a, b, c, d, x, z );
					if ( cells.TryAdd( key, wanted.Count ) ) wanted.Add( (key, a, b, c, d, x, z) );
				}
			if ( wanted.Count == 0 ) return (cells, pages);

			var colours = Formats.Surface.Texture( set.Atlas );
			var bumps = set.AtlasNormal is null ? null : Formats.Surface.Texture( set.AtlasNormal );
			var colourTiles = new TextureData[16];
			var normalTiles = new TextureData[16];
			const int size = GroundSet.CellPixels * 4;
			TextureData ColourTile( int p ) => colourTiles[p] ??= GroundSet.Resize( GroundSet.Tile( colours, p ), size );
			TextureData NormalTile( int p ) => normalTiles[p] ??= GroundSet.Resize( Formats.Surface.Normals( GroundSet.Tile( bumps, p ) ), size );

			for ( int first = 0; first < wanted.Count; first += PerPage )
			{
				var colour = new byte[GroundSet.Page * GroundSet.Page * 4];
				var normal = bumps is null ? null : new byte[colour.Length];
				for ( int i = first; i < Math.Min( first + PerPage, wanted.Count ); i++ )
				{
					var w = wanted[i];
					GroundSet.Blend( [ColourTile( w.P00 ), ColourTile( w.P10 ), ColourTile( w.P01 ), ColourTile( w.P11 )], w.X, w.Z, colour, i - first );
					if ( normal is not null )
						GroundSet.Blend( [NormalTile( w.P00 ), NormalTile( w.P10 ), NormalTile( w.P01 ), NormalTile( w.P11 )], w.X, w.Z, normal, i - first );
				}
				pages.Add( Host.PageMaterial( $"{Path}/blend{pages.Count}", new TextureData( GroundSet.Page, GroundSet.Page, colour ),
					normal is null ? null : new TextureData( GroundSet.Page, GroundSet.Page, normal ) ) );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"{file}: could not blend the ground: {e.Message}" );
			cells.Clear();
		}
		return (cells, pages);
	}

	void Terrain( MapData map )
	{
		var plain = Material.Load( "materials/default.vmat" );
		var set = GroundSet.Find( Host.Library, map.TextureSet );
		if ( set is null ) Log.Warning( $"{file}: ground textures {map.TextureSet} not found" );
		var materials = new Dictionary<int, Material>();

		Material MaterialFor( int paint )
		{
			if ( materials.TryGetValue( paint, out var found ) ) return found;
			try
			{
				if ( set is not null )
					found = paint < 16 ? Host.GroundMaterial( set.Atlas, set.AtlasNormal, paint )
						: Host.GroundMaterial( set.Side[paint - 16], set.SideNormal[paint - 16], -1 );
			}
			catch ( Exception e ) { Log.Warning( $"{file}: ground paint {paint}: {e.Message}" ); }
			return materials[paint] = found ?? plain;
		}

		float Height( int x, int z ) => map.Heights[Math.Clamp( z, 0, map.Height - 1 ) * map.Width + Math.Clamp( x, 0, map.Width - 1 )];
		// s&box X is game Z and s&box Y is game X.
		Vector3 Normal( int x, int z ) => new Vector3( Height( x, z - 1 ) - Height( x, z + 1 ), Height( x - 1, z ) - Height( x + 1, z ), 2 * CellSize ).Normal;

		var blends = Blends( map, set );

		for ( int top = 0; top < map.Height - 1; top += Chunk )
			for ( int left = 0; left < map.Width - 1; left += Chunk )
			{
				int columns = Math.Min( Chunk, map.Width - 1 - left ) + 1, rows = Math.Min( Chunk, map.Height - 1 - top ) + 1;

				// Collision: the plain grid.
				var positions = new List<Vector3>( columns * rows );
				var bounds = new BBox();
				for ( int j = 0; j < rows; j++ )
					for ( int i = 0; i < columns; i++ )
					{
						var at = ModelLoader.Position( new V3( (left + i) * CellSize, Height( left + i, top + j ), (top + j) * CellSize ) );
						bounds = positions.Count == 0 ? new BBox( at, at ) : bounds.AddPoint( at );
						positions.Add( at );
					}
				var indices = new List<int>();
				for ( int j = 0; j + 1 < rows; j++ )
					for ( int i = 0; i + 1 < columns; i++ )
					{
						int a = j * columns + i, b = a + 1, c = a + columns, d = c + 1;
						indices.AddRange( [a, c, b, b, c, d] );
					}

				// Drawing: one mesh per paint. A cell whose four samples differ is cut in four, one quarter per sample.
				var surfaces = new Dictionary<(int Paint, bool AlongX), GroundMesh>();
				var pages = new Dictionary<Material, GroundMesh>();

				// Corners are counted in half cells, so (2x + 1) is the middle of a cell.
				void Quad( int paint, int x, int z, int x0, int z0, int size )
				{
					var normal = Normal( x + (x0 + size > 1 ? 1 : 0), z + (z0 + size > 1 ? 1 : 0) );
					// Cliffs take their picture along whichever horizontal axis the face runs.
					bool alongX = paint < 16 || MathF.Abs( normal.x ) > MathF.Abs( normal.y );
					if ( !surfaces.TryGetValue( (paint, alongX), out var surface ) ) surfaces[(paint, alongX)] = surface = new GroundMesh();

					int Corner( int dx, int dz )
					{
						var key = (x * 2 + dx, z * 2 + dz);
						if ( surface.Seen.TryGetValue( key, out var index ) ) return index;
						// Heights lie on the same triangles as the collision grid.
						float h00 = Height( x, z ), h10 = Height( x + 1, z ), h01 = Height( x, z + 1 ), h11 = Height( x + 1, z + 1 );
						float h = (dx, dz) switch
						{
							(0, 0) => h00, (2, 0) => h10, (0, 2) => h01, (2, 2) => h11,
							(1, 0) => (h00 + h10) / 2, (0, 1) => (h00 + h01) / 2, (2, 1) => (h10 + h11) / 2, (1, 2) => (h01 + h11) / 2,
							_ => (h10 + h01) / 2
						};
						float gx = (x + dx / 2f) * CellSize, gz = (z + dz / 2f) * CellSize;
						var n = Vector3.Lerp( Vector3.Lerp( Normal( x, z ), Normal( x + 1, z ), dx / 2f ),
							Vector3.Lerp( Normal( x, z + 1 ), Normal( x + 1, z + 1 ), dx / 2f ), dz / 2f ).Normal;
						var uv = paint < 16 ? new Vector2( gx, gz ) / TileSpan : new Vector2( alongX ? gx : gz, -h ) / SideSpan;
						var tangent = alongX ? new Vector3( 0, 1, 0 ) : new Vector3( 1, 0, 0 );
						surface.Seen[key] = index = surface.Vertices.Count;
						surface.Vertices.Add( new SimpleVertex( ModelLoader.Position( new V3( gx, h, gz ) ), n, tangent, uv ) );
						return index;
					}

					int a = Corner( x0, z0 ), b = Corner( x0 + size, z0 ), c = Corner( x0, z0 + size ), d = Corner( x0 + size, z0 + size );
					surface.Indices.AddRange( [a, c, b, b, c, d] );
				}

				// A cell drawn from its own picture on a page of blends.
				void Blended( Material page, int slot, int x, int z )
				{
					if ( !pages.TryGetValue( page, out var surface ) ) pages[page] = surface = new GroundMesh();
					int first = surface.Vertices.Count;
					for ( int k = 0; k < 4; k++ )
					{
						int dx = k & 1, dz = k >> 1;
						float gx = (x + dx) * CellSize, gz = (z + dz) * CellSize;
						var uv = new Vector2( slot % GroundSet.PerRow * GroundSet.Slot + GroundSet.Gutter + dx * GroundSet.CellPixels,
							slot / GroundSet.PerRow * GroundSet.Slot + GroundSet.Gutter + dz * GroundSet.CellPixels ) / GroundSet.Page;
						surface.Vertices.Add( new SimpleVertex( ModelLoader.Position( new V3( gx, Height( x + dx, z + dz ), gz ) ), Normal( x + dx, z + dz ), new Vector3( 0, 1, 0 ), uv ) );
					}
					surface.Indices.AddRange( [first, first + 2, first + 1, first + 1, first + 2, first + 3] );
				}

				for ( int j = 0; j + 1 < rows; j++ )
					for ( int i = 0; i + 1 < columns; i++ )
					{
						int x = left + i, z = top + j, at = z * map.Width + x;
						int p00 = GroundSet.Paint( map.Cells, at ), p10 = GroundSet.Paint( map.Cells, at + 1 );
						int p01 = GroundSet.Paint( map.Cells, at + map.Width ), p11 = GroundSet.Paint( map.Cells, at + map.Width + 1 );
						if ( p00 == p10 && p00 == p01 && p00 == p11 ) Quad( p00, x, z, 0, 0, 2 );
						else if ( blends.Cells.TryGetValue( BlendKey( p00, p10, p01, p11, x, z ), out var slot ) ) Blended( blends.Pages[slot / PerPage], slot % PerPage, x, z );
						else
						{
							Quad( p00, x, z, 0, 0, 1 );
							Quad( p10, x, z, 1, 0, 1 );
							Quad( p01, x, z, 0, 1, 1 );
							Quad( p11, x, z, 1, 1, 1 );
						}
					}

				var builder = Model.Builder.WithName( $"{Path}/terrain_{left}_{top}.vmdl" );
				foreach ( var (material, surface) in surfaces.Select( e => (MaterialFor( e.Key.Paint ), e.Value) )
					.Concat( pages.Select( e => (e.Key, e.Value) ) ) )
				{
					var mesh = new Mesh( material ) { Bounds = bounds };
					mesh.CreateVertexBuffer( surface.Vertices.Count, SimpleVertex.Layout, surface.Vertices );
					mesh.CreateIndexBuffer( surface.Indices.Count, surface.Indices );
					builder.AddMesh( mesh );
				}
				var model = builder.AddCollisionMesh( positions, indices ).AddTraceMesh( positions, indices ).Create();

				var go = new GameObject( true, "Terrain" ) { IsStatic = true };
				go.Tags.Add( "world" );
				go.AddComponent<ModelRenderer>().Model = model;
				go.AddComponent<ModelCollider>().Model = model;
			}
	}

	void Entities( MapData map )
	{
		var templates = Host.Templates();
		var models = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		var layers = new Dictionary<string, List<GameObject>>( StringComparer.OrdinalIgnoreCase );
		var missing = new Dictionary<string, int>();
		var drawn = new Dictionary<string, int>();
		static void Count( Dictionary<string, int> tally, string key ) => tally[key] = tally.GetValueOrDefault( key ) + 1;
		void Keep( string layer, GameObject go )
		{
			if ( !layers.TryGetValue( layer, out var members ) ) layers[layer] = members = new();
			members.Add( go );
		}
		Model ModelFor( string chunk, Template template )
		{
			if ( string.IsNullOrEmpty( chunk ) || MapData.IsEditorModel( chunk ) ) return null;
			if ( models.TryGetValue( chunk, out var found ) ) return found;
			var asset = Host.Library.Find( chunk, template.Asset, AssetKind.Model );
			var model = asset is null ? null : Model.Load( Host.PathOf( asset ) );
			if ( model is null || model.IsError ) { Count( missing, $"{template.Name}: no model {chunk}" ); model = null; }
			return models[chunk] = model;
		}

		foreach ( var placed in map.Entities )
		{
			try
			{
				if ( placed.Light is { } lamp )
				{
					var at = ModelLoader.Position( placed.Position + lamp.Offset );
					var go = new GameObject( true, "Light" ) { WorldPosition = at };
					var light = go.AddComponent<PointLight>();
					light.LightColor = LightColour( lamp.Colour );
					light.Radius = lamp.Radius * ModelLoader.Scale;
					light.Shadows = false;
					Keep( placed.Layer, go );
				}
				if ( placed.Template == uint.MaxValue ) continue;

				// Templates without a model (logic, markers) are expected; unknown ids are not.
				if ( !templates.TryGetValue( placed.Template, out var template ) )
				{
					Count( missing, $"unknown template {placed.Template}" );
					continue;
				}
				if ( string.IsNullOrEmpty( template.Model ) && template.States is null ) continue;

				var position = ModelLoader.Position( placed.Position );
				var rotation = ModelLoader.Turn( placed.Rotation );
				float scale = placed.Scale( template );
				// Torch flames, smoke and the like that the template carries.
				foreach ( var link in Host.LinksOf( template.Asset ) )
				{
					if ( link.Sound || Host.EffectPath( link.Id ) is not { } effect || PrefabFile.Load( effect ) is not { } flame ) continue;
					Keep( placed.Layer, GameObject.Clone( flame, new Transform( position + rotation * ModelLoader.Position( link.Offset ) * scale, rotation, scale ) ) );
				}
				// Creatures and their spawners come alive.
				if ( Host.Library.Find( template.Model, template.Asset, AssetKind.Model ) is { } creature
					&& Host.PrefabFor( creature ) is { } path && PrefabFile.Load( path ) is { } prefab )
				{
					Keep( placed.Layer, GameObject.Clone( prefab, new Transform( position, rotation, scale ) ) );
					continue;
				}

				var model = ModelFor( template.Model, template );
				var looks = template.States?.Select( c => ModelFor( c, template ) ).ToArray();
				if ( model is null && looks?.Any( m => m is not null ) != true ) continue;
				Count( drawn, Formats.Library.Namespace( template.Model ) );

				var thing = new GameObject( true, template.Name ) { WorldPosition = position, WorldRotation = rotation, WorldScale = scale, IsStatic = true };
				// Pieces with several looks stay out of "world", so they can be picked in the context menu.
				if ( looks is null ) thing.Tags.Add( "world" );
				var renderer = thing.AddComponent<ModelRenderer>();
				var collider = thing.AddComponent<ModelCollider>();
				renderer.Model = model;
				collider.Model = model;
				collider.Enabled = model is not null;
				bool unseen = MapData.IsUnseen( template.Model, template.Name );
				renderer.Enabled = model is not null && !unseen;
				if ( looks is not null )
				{
					var piece = thing.AddComponent<MapPiece>();
					piece.Unseen = unseen;
					piece.PieceName = placed.Script;
					piece.Base = model;
					piece.Looks = looks.ToList();
				}
				Keep( placed.Layer, thing );
			}
			catch ( Exception e ) { Count( missing, $"template {placed.Template}: {e.Message}" ); }
		}
		foreach ( var (layer, members) in layers )
		{
			var group = new GameObject( true, $"Layer {layer}" ).AddComponent<MapLayer>();
			group.Layer = layer;
			group.Members = members;
		}
		foreach ( var (what, count) in missing.OrderByDescending( e => e.Value ).Take( 60 ) )
			Log.Warning( $"{file}: missing x{count}: {what}" );
		Log.Info( $"{file}: placed models by namespace: {string.Join( ", ", drawn.OrderByDescending( e => e.Value ).Select( e => $"{e.Key} {e.Value}" ) )}" );
	}

	/// <summary>The object that holds the map's settings, for the Overlord Map menu addon.</summary>
	void Controls( MapData map, Vector3 at )
	{
		if ( map.States.Count == 0 && map.Scripts.Count == 0 ) return;
		var go = new GameObject( true, "Map Settings" ) { WorldPosition = at };
		bool tower = map.Scripts.Any( s => s.Name.StartsWith( "_S03_Fixed", StringComparison.OrdinalIgnoreCase ) );
		var control = tower ? go.AddComponent<TowerControl>() : go.AddComponent<MapControl>();
		control.StateNames = map.States.Select( s => s.Name ).ToList();
		control.Rows = map.States.SelectMany( ( s, i ) => s.Rows.Select( r => $"{i}|{r.Value}|{r.Layer}" ) ).ToList();
		control.Scripts = map.Scripts.SelectMany( s => s.Pieces.Where( p => p.Value.Count == 1 ).Select( p => $"{s.Name}|{p.Value.First()}|{p.Key}" ) ).ToList();
		control.Bought = map.Scripts.SelectMany( s => s.ByMeta ).Distinct().Select( m => $"{m.Meta}|{m.Piece}" ).ToList();
		Log.Info( $"{file}: map states: {string.Join( ", ", control.StateNames )}; scripts that set pieces: {map.Scripts.Count}" );
	}
}
