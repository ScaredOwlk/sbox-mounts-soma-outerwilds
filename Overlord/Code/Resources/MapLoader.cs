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

		var sun = new GameObject( true, "Sun" ) { WorldRotation = Rotation.From( 50, 35, 0 ) };
		sun.AddComponent<DirectionalLight>().SkyColor = new Color( 0.4f, 0.45f, 0.55f );

		if ( map.Heights.Length > 0 ) Terrain( map );
		Entities( map );

		// No player start has been decoded yet: spawn in the middle, above the ground.
		int x = map.Width / 2, z = map.Height / 2;
		float ground = map.Heights.Length > 0 ? map.Heights[z * map.Width + x] : 0;
		var spawn = new GameObject( true, "Spawn" ) { WorldPosition = ModelLoader.Position( new V3( x * CellSize, ground + 2, z * CellSize ) ) };
		spawn.AddComponent<SpawnPoint>();
	}

	void Terrain( MapData map )
	{
		var material = Material.Load( "materials/default.vmat" );
		for ( int top = 0; top < map.Height - 1; top += Chunk )
			for ( int left = 0; left < map.Width - 1; left += Chunk )
			{
				int columns = Math.Min( Chunk, map.Width - 1 - left ) + 1, rows = Math.Min( Chunk, map.Height - 1 - top ) + 1;
				var vertices = new List<SimpleVertex>( columns * rows );
				var positions = new List<Vector3>( columns * rows );
				var bounds = new BBox();
				float Height( int x, int z ) => map.Heights[Math.Clamp( z, 0, map.Height - 1 ) * map.Width + Math.Clamp( x, 0, map.Width - 1 )];
				for ( int j = 0; j < rows; j++ )
					for ( int i = 0; i < columns; i++ )
					{
						int x = left + i, z = top + j;
						var at = ModelLoader.Position( new V3( x * CellSize, Height( x, z ), z * CellSize ) );
						// s&box X is game Z and s&box Y is game X.
						var normal = new Vector3( Height( x, z - 1 ) - Height( x, z + 1 ), Height( x - 1, z ) - Height( x + 1, z ), 2 * CellSize ).Normal;
						bounds = positions.Count == 0 ? new BBox( at, at ) : bounds.AddPoint( at );
						positions.Add( at );
						vertices.Add( new SimpleVertex( at, normal, Vector3.Forward, new Vector2( x, z ) * 0.25f ) );
					}

				var indices = new List<int>();
				for ( int j = 0; j + 1 < rows; j++ )
					for ( int i = 0; i + 1 < columns; i++ )
					{
						int a = j * columns + i, b = a + 1, c = a + columns, d = c + 1;
						indices.AddRange( [a, c, b, b, c, d] );
					}

				var mesh = new Mesh( material ) { Bounds = bounds };
				mesh.CreateVertexBuffer( vertices.Count, SimpleVertex.Layout, vertices );
				mesh.CreateIndexBuffer( indices.Count, indices );
				var model = Model.Builder.WithName( $"{Path}/terrain_{left}_{top}.vmdl" )
					.AddMesh( mesh ).AddCollisionMesh( positions, indices ).AddTraceMesh( positions, indices ).Create();

				var go = new GameObject( true, "Terrain" ) { IsStatic = true };
				go.Tags.Add( "world" );
				go.AddComponent<ModelRenderer>().Model = model;
				go.AddComponent<ModelCollider>().Model = model;
			}
	}

	void Entities( MapData map )
	{
		var templates = Host.Templates();
		var byModel = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		int missing = 0;
		foreach ( var placed in map.Entities )
		{
			if ( !templates.TryGetValue( placed.Template, out var template ) || string.IsNullOrEmpty( template.Model ) )
			{
				missing++;
				continue;
			}
			var asset = Host.Library.Find( template.Model, template.Asset, AssetKind.Model );
			if ( asset is null ) { missing++; continue; }

			var position = ModelLoader.Position( placed.Position );
			var rotation = ModelLoader.Turn( placed.Rotation );
			// Creatures and their spawners come alive.
			if ( Host.PrefabFor( asset ) is { } path && PrefabFile.Load( path ) is { } prefab )
			{
				GameObject.Clone( prefab, new Transform( position, rotation ) );
				continue;
			}

			if ( !byModel.TryGetValue( template.Model, out var model ) )
				byModel[template.Model] = model = Model.Load( Host.PathOf( asset ) );
			if ( model is null || model.IsError ) { missing++; continue; }
			var go = new GameObject( true, template.Name ) { WorldPosition = position, WorldRotation = rotation, IsStatic = true };
			go.Tags.Add( "world" );
			go.AddComponent<ModelRenderer>().Model = model;
			go.AddComponent<ModelCollider>().Model = model;
		}
		if ( missing > 0 ) Log.Info( $"{file}: {missing} of {map.Entities.Count} placed objects had no model" );
	}
}
