using System.Runtime.InteropServices;

namespace OverlordMount;

internal sealed class ModelLoader( Asset asset ) : ResourceLoader<OverlordBaseMount>
{
	/// <summary>s&amp;box units per game unit.</summary>
	internal const float Scale = 39.37f;
	const int MaxClips = 80;

	internal static Vector3 Position( V3 v ) => new Vector3( v.Z, v.X, v.Y ) * Scale;
	static Vector3 Direction( V3 v ) => new( v.Z, v.X, v.Y );
	internal static Rotation Turn( Q q ) => new( q.Z, q.X, q.Y, q.W );

	[StructLayout( LayoutKind.Sequential )]
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.BlendIndices] public Color32 Indices;
		[VertexLayout.BlendWeight] public Color32 Weights;
	}

	protected override object Load()
	{
		var data = Geometry.Model( asset );
		var bones = data.Bones;
		var world = new M4[bones.Length];
		var names = new string[bones.Length];
		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var builder = Model.Builder.WithName( Path );
		if ( bones.Length > 256 ) throw new InvalidDataException( "More than 256 bones" );

		for ( int i = 0; i < bones.Length; i++ )
		{
			int parent = bones[i].Parent;
			world[i] = parent < 0 ? bones[i].Local : bones[i].Local * world[parent];
			names[i] = bones[i].Name;
			for ( int n = 2; !used.Add( names[i] ); n++ ) names[i] = $"{bones[i].Name}_{n}";
			builder.AddBone( names[i], Position( world[i].Row( 3 ) ), Turn( world[i].Rotation() ), parent < 0 ? null : names[parent] );
		}

		var physics = new List<Vector3>();
		var triangles = new List<int>();
		foreach ( var slot in data.Slots )
		{
			var meshAsset = Host.Library.Find( slot.Mesh, asset, AssetKind.Mesh );
			if ( meshAsset is null ) continue;
			try
			{
				var mesh = Geometry.Mesh( meshAsset );
				var material = Host.LoadMaterial( Host.Library.Find( string.IsNullOrEmpty( slot.Material ) ? mesh.Material : slot.Material, asset, AssetKind.Material ) )
					?? Material.Load( "materials/default.vmat" );
				Add( builder, mesh, slot, bones, world, material, physics, triangles );
			}
			catch ( Exception e ) { Log.Warning( $"{Path}: {meshAsset.Name}: {e.Message}" ); }
		}
		if ( triangles.Count > 0 )
		{
			builder.AddCollisionMesh( physics, triangles );
			builder.AddTraceMesh( physics, triangles );
		}
		if ( bones.Length > 0 ) Animate( builder, data, names );
		return builder.Create();
	}

	static void Add( ModelBuilder builder, MeshData mesh, Slot slot, BoneData[] bones, M4[] world, Material material, List<Vector3> physics, List<int> triangles )
	{
		var palette = slot.SkinIds.Select( id => Array.FindIndex( bones, b => b.SkinId == id ) ).ToArray();
		bool skinned = mesh.Skinned && mesh.InverseBind.Count > 0;
		int rigid = !mesh.Skinned && mesh.InverseBind.Count == 0 && palette.Length == 1 ? palette[0] : -1;

		var toWorld = new M4[mesh.InverseBind.Count];
		for ( int i = 0; i < toWorld.Length; i++ )
			toWorld[i] = i < palette.Length && palette[i] >= 0 ? mesh.InverseBind[i] * world[palette[i]] : mesh.Placement;

		var vertices = new List<Vertex>( mesh.Vertices.Length );
		var bounds = new BBox();
		int first = physics.Count;
		for ( int i = 0; i < mesh.Vertices.Length; i++ )
		{
			var v = mesh.Vertices[i];
			V3 position = default, normal = default, tangent = default;
			Span<int> index = stackalloc int[3];
			Span<float> weight = stackalloc float[3];
			if ( skinned )
			{
				int[] local = [v.B0, v.B1, v.B2];
				float[] w = [v.W0, v.W1, v.W2];
				float total = 0;
				for ( int k = 0; k < 3; k++ )
				{
					if ( w[k] <= 0 || local[k] >= toWorld.Length ) continue;
					var m = toWorld[local[k]];
					position += m.Point( v.Position ) * w[k];
					normal += m.Direction( v.Normal ) * w[k];
					tangent += m.Direction( new V3( v.Tx, v.Ty, v.Tz ) ) * w[k];
					index[k] = local[k] < palette.Length ? Math.Max( palette[local[k]], 0 ) : 0;
					weight[k] = w[k];
					total += w[k];
				}
				if ( total > 0 ) position *= 1 / total;
				else
				{
					position = mesh.Placement.Point( v.Position );
					weight[0] = 1;
				}
			}
			else
			{
				var m = rigid >= 0 ? world[rigid] : mesh.Placement;
				position = m.Point( v.Position );
				normal = m.Direction( v.Normal );
				tangent = m.Direction( new V3( v.Tx, v.Ty, v.Tz ) );
				index[0] = Math.Max( rigid, 0 );
				weight[0] = 1;
			}

			float sum = MathF.Max( weight[0] + weight[1] + weight[2], 1e-6f );
			int b1 = (int)(weight[1] / sum * 255), b2 = (int)(weight[2] / sum * 255);
			var at = Position( position );
			bounds = i == 0 ? new BBox( at, at ) : bounds.AddPoint( at );
			physics.Add( at );
			vertices.Add( new Vertex
			{
				Position = at,
				Normal = Direction( normal.Normal ),
				Tangent = new Vector4( Direction( tangent.Normal ), v.Tw < 0 ? -1 : 1 ),
				Uv = new Vector2( v.Uv.X, v.Uv.Y ),
				Indices = new Color32( (byte)index[0], (byte)index[1], (byte)index[2], 0 ),
				Weights = new Color32( (byte)(255 - b1 - b2), (byte)b1, (byte)b2, 0 )
			} );
		}

		// Source triangles are clockwise; s&box wants counter clockwise.
		var indices = new List<int>( mesh.Indices.Length );
		for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
		{
			int a = mesh.Indices[i], b = mesh.Indices[i + 2], c = mesh.Indices[i + 1];
			indices.Add( a ); indices.Add( b ); indices.Add( c );
			triangles.Add( first + a ); triangles.Add( first + b ); triangles.Add( first + c );
		}
		if ( indices.Count == 0 ) return;
		var result = new Mesh( material ) { Bounds = bounds };
		result.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
		result.CreateIndexBuffer( indices.Count, indices );
		builder.AddMesh( result );
	}

	void Animate( ModelBuilder builder, ModelData data, string[] names )
	{
		var bones = data.Bones;
		var set = bones.Select( b => b.Name ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var candidates = data.Animations.Select( c => (Asset: Host.Library.Find( c, asset, AssetKind.Animation ), Linked: true) )
			.Concat( asset.Pack.Assets.Where( a => a.Kind == AssetKind.Animation ).Select( a => (Asset: a, Linked: false) ) );

		var seen = new HashSet<Asset>();
		var taken = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (clipAsset, linked) in candidates )
		{
			if ( seen.Count >= MaxClips ) break;
			if ( clipAsset is null || seen.Contains( clipAsset ) ) continue;
			ClipData clip;
			try { clip = Geometry.Clip( clipAsset ); }
			catch ( Exception e ) { Log.Warning( $"{Path}: {clipAsset.Name}: {e.Message}" ); continue; }
			if ( !linked && !Catalog.Fits( clip, set ) ) continue;
			seen.Add( clipAsset );

			var tracks = new Dictionary<string, TrackData>( StringComparer.OrdinalIgnoreCase );
			foreach ( var t in clip.Tracks ) tracks.TryAdd( t.Bone, t );
			float fps = clip.Fps is > 1 and < 240 ? clip.Fps.Value : 30;
			int frames = (int)Math.Min( Math.Ceiling( clip.DurationUs / 1e6 * fps ) + 1, 1800 );
			var name = clipAsset.Name;
			for ( int n = 2; !taken.Add( name ); n++ ) name = $"{clipAsset.Name}_{n}";

			var animation = builder.AddAnimation( name, fps );
			animation.Looping = !new[] { Motion.Death, Motion.Melee, Motion.Ranged, Motion.Cast, Motion.Jump }.Any( m => Catalog.Pick( [name], m ) is not null );
			for ( int frame = 0; frame < frames; frame++ )
			{
				double time = frame * 1e6 / fps;
				var pose = new List<Transform>( bones.Length );
				for ( int i = 0; i < bones.Length; i++ )
				{
					var position = bones[i].Local.Row( 3 );
					var rotation = bones[i].Local.Rotation();
					if ( tracks.TryGetValue( bones[i].Name, out var track ) )
					{
						if ( track.Positions.Count > 0 ) position = Sample( track.Positions, time );
						if ( track.Rotations.Count > 0 )
						{
							double perUs = track.FramesPerUs > 0 ? track.FramesPerUs : fps / 1e6;
							var q = track.Rotations[(int)Math.Clamp( Math.Round( time * perUs ), 0, track.Rotations.Count - 1 )];
							rotation = Flipped( bones[i] ) ? q.Conjugate : q;
						}
					}
					pose.Add( new Transform( Position( position ), Turn( rotation ) ) );
				}
				animation.AddFrame( pose );
			}
		}
	}

	/// <summary>Whether the stored quaternion convention is the inverse of the rest matrix.</summary>
	static bool Flipped( BoneData bone )
	{
		M4 same = M4.From( bone.Rotation ), inverse = M4.From( bone.Rotation.Conjugate );
		float a = 0, b = 0;
		for ( int row = 0; row < 3; row++ )
		{
			var rest = bone.Local.Row( row ).Normal;
			a += (same.Row( row ) - rest).Length;
			b += (inverse.Row( row ) - rest).Length;
		}
		return b + 0.01f < a;
	}

	static V3 Sample( List<(uint Time, V3 Value)> keys, double time )
	{
		if ( time <= keys[0].Time ) return keys[0].Value;
		int low = 0, high = keys.Count - 1;
		if ( time >= keys[high].Time ) return keys[high].Value;
		while ( high - low > 1 )
		{
			int middle = (low + high) / 2;
			if ( keys[middle].Time <= time ) low = middle;
			else high = middle;
		}
		float f = (float)((time - keys[low].Time) / Math.Max( 1.0, (double)keys[high].Time - keys[low].Time ));
		return keys[low].Value + (keys[high].Value - keys[low].Value) * f;
	}
}
