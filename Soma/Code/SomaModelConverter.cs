using System;
using System.Runtime.InteropServices;
using Soma.Collada;
using NMat = System.Numerics.Matrix4x4;
using NQuat = System.Numerics.Quaternion;
using NVec2 = System.Numerics.Vector2;
using NVec3 = System.Numerics.Vector3;

namespace Soma;

[StructLayout( LayoutKind.Sequential )]
struct SomaStaticVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord] public Vector2 TexCoord;
}

[StructLayout( LayoutKind.Sequential )]
struct SomaSkinnedVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord] public Vector2 TexCoord;
	[VertexLayout.BlendIndices] public Color32 Indices;
	[VertexLayout.BlendWeight] public Color32 Weights;
}

/// <summary>
/// Converts an HPL3 entity (Collada mesh + Collada animation clips) into an s&amp;box Model.
/// </summary>
public static class SomaModelConverter
{
	/// <summary>Flip triangle winding if faces render inside-out.</summary>
	public const bool FlipWinding = false;

	/// <summary>Animation sample rate used when resampling Collada curves.</summary>
	public const float SampleRate = 30f;

	const float InchesPerMeter = 39.3701f;
	const int MaxBones = 255;

	/// <summary>Collada space → s&amp;box space (Z up, X forward, inches).</summary>
	readonly struct Basis
	{
		public readonly NMat C, CInv, R;

		public Basis( Dae dae )
		{
			R = dae.UpAxis.ToUpperInvariant() switch
			{
				// Y-up, +Z front → s&box (x,y,z) = (z, x, y)
				"Y_UP" => new NMat( 0, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 1 ),
				// Z-up, -Y front → s&box (x,y,z) = (-y, x, z)
				"Z_UP" => new NMat( 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 ),
				_ => NMat.Identity,
			};
			var s = dae.Meter * InchesPerMeter;
			C = R * NMat.CreateScale( s );
			CInv = NMat.CreateScale( 1f / s ) * NMat.Transpose( R );
		}

		/// <summary>Re-express a Collada-space transform in s&amp;box space.</summary>
		public NMat Conj( NMat m ) => CInv * m * C;
	}

	public static Model Build( SomaMount host, SomaEntity ent )
	{
		var meshPath = ent.ResolvedMesh ?? ent.Path;
		using var meshStream = host.Open( meshPath );
		var dae = Dae.Load( meshStream );
		var basis = new Basis( dae );

		var clips = new List<(SomaAnimationRef Ref, Dae Dae)>();
		foreach ( var a in ent.Animations )
		{
			var path = host.ResolveAnimation( a.File );
			if ( path is null ) { Log.Warning( $"[SOMA] {ent.Path}: animation '{a.Name}' file not found: {a.File}" ); continue; }
			try { using var clipStream = host.Open( path ); clips.Add( (a, Dae.Load( clipStream )) ); }
			catch ( Exception e ) { Log.Warning( $"[SOMA] Animation {a.File}: {e.Message}" ); }
		}

		var hasSkin = dae.AllNodes.Any( n => n.Instances.Any( i => i.IsController && dae.Skins.ContainsKey( i.Url ?? "" ) ) );
		List<DaeNode> bones = null;
		if ( hasSkin || clips.Count > 0 )
			bones = SelectBones( dae, clips );

		var skeletal = bones is not null;
		var boneIndex = skeletal ? bones.Select( ( b, i ) => (b, i) ).ToDictionary( x => x.b, x => x.i ) : null;

		var mb = Model.Builder.WithName( ent.Path );

		// ---- skeleton
		if ( skeletal )
		{
			var names = UniqueNames( bones );
			for ( int i = 0; i < bones.Count; i++ )
			{
				// Model.Builder.AddBone takes the bind pose in MODEL space (the parent name only builds the hierarchy).
				// Animation frames, in contrast, are parent-local. Passing local transforms here tears skinned meshes apart.
				var parent = BoneParent( bones[i], boneIndex );
				var tx = ToTransform( basis.Conj( bones[i].World ) );
				mb.AddBone( names[i], tx.Position, tx.Rotation, parent is null ? null : names[boneIndex[parent]] );
			}
		}

		// ---- meshes
		var allPoints = new List<Vector3>();
		foreach ( var node in dae.AllNodes )
		{
			if ( IsColliderNode( node ) ) continue; // collision only, never drawn

			foreach ( var inst in node.Instances )
			{
				if ( inst.Url is null ) continue;

				DaeSkin skin = null;
				DaeGeometry geo;
				if ( inst.IsController )
				{
					if ( !dae.Skins.TryGetValue( inst.Url, out skin ) || skin.GeometryId is null ) continue;
					if ( !dae.Geometries.TryGetValue( skin.GeometryId, out geo ) ) continue;
				}
				else if ( !dae.Geometries.TryGetValue( inst.Url, out geo ) ) continue;

				foreach ( var prim in geo.Primitives )
				{
					var material = ResolveMaterial( host, dae, inst, prim.MaterialSymbol );
					var mesh = skeletal
						? BuildSkinned( dae, basis, node, skin, prim, boneIndex, material, allPoints )
						: BuildStatic( basis, node, prim, material, allPoints );
					if ( mesh is not null )
						mb.AddMesh( mesh );
				}
			}
		}

		// ---- physics: a convex hull is a reasonable stand-in for HPL's hand-made body shapes
		if ( ent.HasBodies && !ent.LooksLikeNpc )
		{
			var shapeHulls = ShapeHulls( ent );
			if ( shapeHulls.Count > 0 )
			{
				// HPL collides with the shapes the .ent lists (boxes, cylinders...), which fit tables, shelves and chairs
				// far better than one hull around the whole mesh.
				var mass = ent.Mass > 0 ? ent.Mass : 10f;
				var body = mb.AddBody( mass );
				foreach ( var hull in shapeHulls ) body.AddHull( hull );
				mb.WithMass( mass );
			}
			else if ( allPoints.Count >= 4 )
			{
				var mass = ent.Mass > 0 ? ent.Mass : EstimateMass( allPoints );
				mb.AddBody( mass ).AddHull( Subsample( allPoints, 1024 ).ToArray() );
				mb.WithMass( mass );
			}
		}

		// ---- animations
		var baked = 0;
		if ( skeletal )
		{
			// Some characters' clips are exported facing sideways; the entity's mesh offsets put them back (see SomaAnimMath).
			var offset = NMat.Identity;
			var rotation = ent.VarVec3( "MeshRotationOffset" ) ?? Vector3.Zero;
			var position = ent.VarVec3( "MeshPositionOffset" ) ?? Vector3.Zero;
			if ( rotation != Vector3.Zero || position != Vector3.Zero )
			{
				if ( dae.UpAxis.Equals( "Y_UP", StringComparison.OrdinalIgnoreCase ) )
					offset = SomaAnimMath.MeshOffset( new NVec3( rotation.x, rotation.y, rotation.z ), new NVec3( position.x, position.y, position.z ), dae.Meter );
				else
					Log.Warning( $"[SOMA] {ent.Path}: mesh offsets are only handled for Y up files" );
			}

			foreach ( var (aref, adae) in clips )
				if ( AddAnimation( mb, dae, basis, bones, boneIndex, aref, adae, ent.Path, offset ) ) baked++;
		}
		Log.Info( $"[SOMA] {ent.Path}: {(skeletal ? bones.Count : 0)} bones, skinned={hasSkin}, {baked}/{ent.Animations.Count} animations baked" );

		return mb.Create();
	}

	// ------------------------------------------------------------------ map static objects

	/// <summary>HPL3 keeps collision-only meshes in the same file, named "_collider..." or "_charcollider...".</summary>
	static bool IsColliderNode( DaeNode node ) =>
		node.DisplayName.StartsWith( "_collider", StringComparison.OrdinalIgnoreCase ) ||
		node.DisplayName.StartsWith( "_charcollider", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// A static object as it's used in a map: collision follows the triangles (a hull would seal up doorways),
	/// using the file's own collider meshes if it has any.
	/// </summary>
	public static (Model Model, bool Collides) BuildStaticObject( SomaMount host, string rel, string modelName )
	{
		using var stream = host.Open( rel );
		var dae = Dae.Load( stream );
		var basis = new Basis( dae );
		var mb = Model.Builder.WithName( modelName );

		var colliders = dae.AllNodes.Any( IsColliderNode );
		var points = new List<Vector3>();
		var triangles = new List<int>();
		var drawn = new List<Vector3>();

		foreach ( var node in dae.AllNodes )
		{
			var collider = IsColliderNode( node );

			foreach ( var inst in node.Instances )
			{
				if ( inst.Url is null || !dae.Geometries.TryGetValue( inst.Url, out var geo ) ) continue;

				foreach ( var prim in geo.Primitives )
				{
					if ( !collider )
						mb.AddMesh( BuildStatic( basis, node, prim, ResolveMaterial( host, dae, inst, prim.MaterialSymbol ), drawn ) );

					if ( collider != colliders ) continue;

					var first = points.Count;
					var xf = node.World * basis.C;
					points.AddRange( prim.Positions.Select( p => V( NVec3.Transform( p, xf ) ) ) );
					triangles.AddRange( Indices( prim ).Select( i => first + i ) );
				}
			}
		}

		var collides = points.Count >= 3 && triangles.Count >= 3;
		if ( collides ) mb.AddCollisionMesh( points, triangles );
		return (mb.Create(), collides);
	}


	// ------------------------------------------------------------------ collision shapes

	/// <summary>Convex hulls (s&amp;box space, inches) for each Box, Cylinder, Capsule and Sphere shape of an entity.</summary>
	static List<Vector3[]> ShapeHulls( SomaEntity ent )
	{
		var result = new List<Vector3[]>();
		foreach ( var shape in ent.Shapes )
		{
			var local = ShapePoints( shape );
			if ( local is null ) continue;

			var rot = Soma.Maps.SomaSpace.HplRotation( new NVec3( shape.Euler[0], shape.Euler[1], shape.Euler[2] ) );
			var origin = new NVec3( shape.Pos[0], shape.Pos[1], shape.Pos[2] );
			var points = new Vector3[local.Count];
			for ( int i = 0; i < points.Length; i++ )
			{
				var p = NVec3.Transform( local[i], rot ) + origin;
				// HPL (x, y, z) metres → s&box (z, x, y) inches
				points[i] = new Vector3( p.Z, p.X, p.Y ) * InchesPerMeter;
			}
			result.Add( points );
		}
		return result;
	}

	static List<NVec3> ShapePoints( SomaShape shape )
	{
		var s = new NVec3( shape.Scale[0], shape.Scale[1], shape.Scale[2] );
		var pts = new List<NVec3>();

		switch ( shape.Type )
		{
			case "Box":
			{
				var h = s * 0.5f;
				for ( int i = 0; i < 8; i++ )
					pts.Add( new NVec3( (i & 1) == 0 ? -h.X : h.X, (i & 2) == 0 ? -h.Y : h.Y, (i & 4) == 0 ? -h.Z : h.Z ) );
				return pts;
			}
			case "Cylinder":
			case "Capsule":
			{
				// Axis along local Y: x is the radius, y the length.
				var r = MathF.Max( 0.001f, s.X );
				var half = s.Y * 0.5f;
				const int segs = 12;
				for ( int i = 0; i < segs; i++ )
				{
					var a = i * MathF.Tau / segs;
					var x = MathF.Cos( a ) * r; var z = MathF.Sin( a ) * r;
					pts.Add( new NVec3( x, -half, z ) );
					pts.Add( new NVec3( x, half, z ) );
				}
				if ( shape.Type == "Capsule" )
				{
					// Hemispherical caps, two rings each.
					foreach ( var (k, sign) in new[] { (0.7071f, 1f), (0.7071f, -1f) } )
					{
						for ( int i = 0; i < segs; i++ )
						{
							var a = i * MathF.Tau / segs;
							pts.Add( new NVec3( MathF.Cos( a ) * r * k, sign * (half + r * k), MathF.Sin( a ) * r * k ) );
						}
						pts.Add( new NVec3( 0, sign * (half + r), 0 ) );
					}
				}
				return pts;
			}
			case "Sphere":
			{
				var r = MathF.Max( 0.001f, s.X );
				pts.Add( new NVec3( 0, r, 0 ) ); pts.Add( new NVec3( 0, -r, 0 ) );
				foreach ( var lat in new[] { -0.9f, -0.45f, 0f, 0.45f, 0.9f } )
				{
					var ring = MathF.Sqrt( 1f - lat * lat ) * r;
					for ( int i = 0; i < 8; i++ )
					{
						var a = i * MathF.Tau / 8;
						pts.Add( new NVec3( MathF.Cos( a ) * ring, lat * r, MathF.Sin( a ) * ring ) );
					}
				}
				return pts;
			}
			default: return null; // mesh shapes etc.: fall back to the render mesh
		}
	}

	// ------------------------------------------------------------------ skeleton

	/// <summary>
	/// Every scene node becomes a bone, so rigidly animated parts (fans, doors) work the same
	/// way as skinned characters. Large scenes are pruned to the nodes that matter.
	/// </summary>
	static List<DaeNode> SelectBones( Dae dae, List<(SomaAnimationRef Ref, Dae Dae)> clips )
	{
		var all = dae.AllNodes.ToList();
		if ( all.Count == 0 ) return null;
		if ( all.Count <= MaxBones ) return all;

		var keep = new HashSet<DaeNode>();
		foreach ( var n in all.Where( n => n.IsJoint || n.Instances.Count > 0 ) ) keep.Add( n );

		var animated = new HashSet<string>( clips.SelectMany( c => c.Dae.Channels ).Select( c => c.NodeId ) );
		foreach ( var n in all.Where( n => (n.Id is not null && animated.Contains( n.Id )) || (n.Name is not null && animated.Contains( n.Name )) ) ) keep.Add( n );

		foreach ( var n in keep.ToList() )
			for ( var p = n.Parent; p is not null; p = p.Parent ) keep.Add( p );

		var pruned = all.Where( keep.Contains ).ToList();
		if ( pruned.Count > MaxBones )
		{
			Log.Warning( $"[SOMA] {pruned.Count} bones exceeds {MaxBones}; importing as a static mesh." );
			return null;
		}
		return pruned;
	}

	static DaeNode BoneParent( DaeNode node, Dictionary<DaeNode, int> boneIndex )
	{
		for ( var p = node.Parent; p is not null; p = p.Parent )
			if ( boneIndex.ContainsKey( p ) ) return p;
		return null;
	}

	static int NearestBone( DaeNode node, Dictionary<DaeNode, int> boneIndex )
	{
		for ( var p = node; p is not null; p = p.Parent )
			if ( boneIndex.TryGetValue( p, out var i ) ) return i;
		return 0;
	}

	static List<string> UniqueNames( List<DaeNode> bones )
	{
		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var result = new List<string>();
		foreach ( var b in bones )
		{
			var name = b.DisplayName;
			var candidate = name;
			for ( int i = 1; !used.Add( candidate ); i++ ) candidate = $"{name}_{i}";
			result.Add( candidate );
		}
		return result;
	}

	// ------------------------------------------------------------------ meshes

	static Material ResolveMaterial( SomaMount host, Dae dae, DaeInstance inst, string symbol )
	{
		string matId = null;
		if ( symbol is not null && !inst.MaterialBinds.TryGetValue( symbol, out matId ) )
			matId = symbol;

		string hint = null;
		if ( matId is not null && !dae.MaterialImages.TryGetValue( matId, out hint ) )
			hint = matId;

		return host.Materials.Get( hint );
	}

	static Mesh BuildStatic( Basis basis, DaeNode node, DaePrimitive prim, Material material, List<Vector3> allPoints )
	{
		var xf = node.World * basis.C;
		var count = prim.Positions.Count;
		var pos = new NVec3[count];
		var nrm = new NVec3[count];
		for ( int i = 0; i < count; i++ )
		{
			pos[i] = NVec3.Transform( prim.Positions[i], xf );
			nrm[i] = SafeNormalize( NVec3.TransformNormal( prim.Normals[i], xf ) );
		}

		var indices = Indices( prim );
		if ( !prim.HasNormals ) ComputeNormals( pos, indices, nrm );
		var tan = ComputeTangents( pos, nrm, prim.Uvs, indices );

		var verts = new List<SomaStaticVertex>( count );
		for ( int i = 0; i < count; i++ )
		{
			verts.Add( new SomaStaticVertex
			{
				Position = V( pos[i] ),
				Normal = V( nrm[i] ),
				Tangent = tan[i],
				TexCoord = new Vector2( prim.Uvs[i].X, prim.Uvs[i].Y ),
			} );
			allPoints.Add( V( pos[i] ) );
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<SomaStaticVertex>( verts.Count, verts.ToArray() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray() );
		mesh.Bounds = BBox.FromPoints( verts.Select( v => v.Position ) );
		return mesh;
	}

	static Mesh BuildSkinned( Dae dae, Basis basis, DaeNode node, DaeSkin skin, DaePrimitive prim,
		Dictionary<DaeNode, int> boneIndex, Material material, List<Vector3> allPoints )
	{
		var count = prim.Positions.Count;
		var pos = new NVec3[count];
		var nrm = new NVec3[count];
		var blend = new (int Bone, float Weight)[count][];

		// Joint skinning matrices: model-space rest pose = v * BSM * IBM_j * JointWorld_j
		NMat[] jointMats = null;
		int[] jointBones = null;
		if ( skin is not null )
		{
			jointMats = new NMat[skin.Joints.Count];
			jointBones = new int[skin.Joints.Count];
			for ( int j = 0; j < skin.Joints.Count; j++ )
			{
				var jn = dae.FindJoint( skin.Joints[j], skin.JointsAreIds );
				var ibm = j < skin.InverseBind.Count ? skin.InverseBind[j] : NMat.Identity;
				jointMats[j] = skin.BindShape * ibm * (jn?.World ?? NMat.Identity);
				jointBones[j] = jn is null ? NearestBone( node, boneIndex ) : NearestBone( jn, boneIndex );
			}
		}

		var rigidBone = NearestBone( node, boneIndex );
		var rigidXf = node.World;

		for ( int i = 0; i < count; i++ )
		{
			var p = prim.Positions[i];
			var n = prim.Normals[i];
			var weights = skin is not null && prim.PositionIndex[i] < skin.Weights.Count
				? skin.Weights[prim.PositionIndex[i]].Where( w => w.Weight > 0 && w.Joint >= 0 && w.Joint < jointMats.Length ).ToArray()
				: null;

			if ( weights is { Length: > 0 } )
			{
				var sp = NVec3.Zero;
				var sn = NVec3.Zero;
				var total = weights.Sum( w => w.Weight );
				foreach ( var (j, w) in weights )
				{
					sp += NVec3.Transform( p, jointMats[j] ) * (w / total);
					sn += NVec3.TransformNormal( n, jointMats[j] ) * (w / total);
				}
				pos[i] = NVec3.Transform( sp, basis.C );
				nrm[i] = SafeNormalize( NVec3.TransformNormal( sn, basis.R ) );

				// Collapse to per-bone weights (several joints can map to one bone after pruning).
				blend[i] = weights
					.GroupBy( w => jointBones[w.Joint] )
					.Select( g => (g.Key, g.Sum( x => x.Weight ) / total) )
					.ToArray();
			}
			else
			{
				var xf = (skin is not null ? skin.BindShape * rigidXf : rigidXf) * basis.C;
				pos[i] = NVec3.Transform( p, xf );
				nrm[i] = SafeNormalize( NVec3.TransformNormal( n, xf ) );
				blend[i] = new[] { (rigidBone, 1f) };
			}
		}

		var indices = Indices( prim );
		if ( !prim.HasNormals ) ComputeNormals( pos, indices, nrm );
		var tan = ComputeTangents( pos, nrm, prim.Uvs, indices );

		var verts = new List<SomaSkinnedVertex>( count );
		for ( int i = 0; i < count; i++ )
		{
			var v = new SomaSkinnedVertex
			{
				Position = V( pos[i] ),
				Normal = V( nrm[i] ),
				Tangent = tan[i],
				TexCoord = new Vector2( prim.Uvs[i].X, prim.Uvs[i].Y ),
			};
			PackWeights( blend[i], ref v );
			verts.Add( v );
			allPoints.Add( v.Position );
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<SomaSkinnedVertex>( verts.Count, verts.ToArray() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray() );
		mesh.Bounds = BBox.FromPoints( verts.Select( x => x.Position ) );
		return mesh;
	}

	/// <summary>Keep the four strongest influences, quantised to bytes that sum to 255.</summary>
	static void PackWeights( (int Bone, float Weight)[] influences, ref SomaSkinnedVertex v )
	{
		var top = influences.OrderByDescending( x => x.Weight ).Take( 4 ).ToArray();
		var sum = top.Sum( x => x.Weight );
		Span<byte> idx = stackalloc byte[4];
		Span<byte> wt = stackalloc byte[4];
		int assigned = 0;
		for ( int k = 0; k < top.Length; k++ )
		{
			idx[k] = (byte)Math.Clamp( top[k].Bone, 0, 255 );
			wt[k] = (byte)MathF.Round( top[k].Weight / sum * 255f );
			assigned += wt[k];
		}
		if ( top.Length > 0 ) wt[0] = (byte)Math.Clamp( wt[0] + (255 - assigned), 0, 255 );

		v.Indices = new Color32( idx[0], idx[1], idx[2], idx[3] );
		v.Weights = new Color32( wt[0], wt[1], wt[2], wt[3] );
	}

	static List<int> Indices( DaePrimitive prim )
	{
		if ( !FlipWinding ) return new List<int>( prim.Indices );
		var r = new List<int>( prim.Indices.Count );
		for ( int i = 0; i + 2 < prim.Indices.Count; i += 3 )
		{
			r.Add( prim.Indices[i] );
			r.Add( prim.Indices[i + 2] );
			r.Add( prim.Indices[i + 1] );
		}
		return r;
	}

	static void ComputeNormals( NVec3[] pos, List<int> idx, NVec3[] nrm )
	{
		for ( int k = 0; k < nrm.Length; k++ ) nrm[k] = NVec3.Zero;
		for ( int i = 0; i + 2 < idx.Count; i += 3 )
		{
			var a = idx[i]; var b = idx[i + 1]; var c = idx[i + 2];
			var n = NVec3.Cross( pos[b] - pos[a], pos[c] - pos[a] );
			nrm[a] += n; nrm[b] += n; nrm[c] += n;
		}
		for ( int i = 0; i < nrm.Length; i++ ) nrm[i] = SafeNormalize( nrm[i] );
	}

	static Vector4[] ComputeTangents( NVec3[] pos, NVec3[] nrm, List<NVec2> uv, List<int> idx )
	{
		var t1 = new NVec3[pos.Length];
		var t2 = new NVec3[pos.Length];
		for ( int i = 0; i + 2 < idx.Count; i += 3 )
		{
			int a = idx[i], b = idx[i + 1], c = idx[i + 2];
			var e1 = pos[b] - pos[a];
			var e2 = pos[c] - pos[a];
			var d1 = uv[b] - uv[a];
			var d2 = uv[c] - uv[a];
			var r = d1.X * d2.Y - d2.X * d1.Y;
			if ( MathF.Abs( r ) < 1e-12f ) continue;
			r = 1f / r;
			var sdir = (e1 * d2.Y - e2 * d1.Y) * r;
			var tdir = (e2 * d1.X - e1 * d2.X) * r;
			t1[a] += sdir; t1[b] += sdir; t1[c] += sdir;
			t2[a] += tdir; t2[b] += tdir; t2[c] += tdir;
		}

		var result = new Vector4[pos.Length];
		for ( int i = 0; i < pos.Length; i++ )
		{
			var n = nrm[i];
			var t = SafeNormalize( t1[i] - n * NVec3.Dot( n, t1[i] ) );
			if ( t == NVec3.Zero ) t = SafeNormalize( NVec3.Cross( n, MathF.Abs( n.Z ) < 0.9f ? NVec3.UnitZ : NVec3.UnitX ) );
			var w = NVec3.Dot( NVec3.Cross( n, t ), t2[i] ) < 0f ? -1f : 1f;
			result[i] = new Vector4( t.X, t.Y, t.Z, w );
		}
		return result;
	}

	// ------------------------------------------------------------------ animation

	/// <summary>Letters and digits only, lower case: "Bip001 Pelvis", "Bip001Pelvis" and "bip001_pelvis" all match.</summary>
	static string Norm( string s )
	{
		if ( s is null ) return null;
		var sb = new System.Text.StringBuilder( s.Length );
		foreach ( var ch in s ) if ( char.IsLetterOrDigit( ch ) ) sb.Append( char.ToLowerInvariant( ch ) );
		return sb.ToString();
	}

	static bool AddAnimation( ModelBuilder mb, Dae mesh, Basis basis, List<DaeNode> bones,
		Dictionary<DaeNode, int> boneIndex, SomaAnimationRef aref, Dae clip, string owner, NMat offset )
	{
		// dae_anim clips keep their position on the shared timeline (idle runs 5.0-10.0 s, walk 4.33-8.03 s).
		var start = clip.AnimationStart;
		var duration = clip.AnimationDuration - start;
		var fullDuration = duration;
		var ranged = false;

		// The scene states which part of the keys is the clip (agent clips often carry a longer, partly unrelated key range).
		if ( clip.SceneStart is { } sceneStart && clip.SceneEnd is { } sceneEnd && sceneEnd - sceneStart >= 0.1f )
		{
			var span = Math.Min( sceneEnd, clip.AnimationDuration ) - Math.Max( sceneStart, clip.AnimationStart );
			if ( span >= 0.1f && (MathF.Abs( sceneStart - start ) > 0.05f || span < duration - 0.05f) )
			{
				start = Math.Max( sceneStart, clip.AnimationStart );
				duration = span;
				ranged = true;
			}
			else if ( span >= 0.1f ) ranged = true;
		}

		// Otherwise cut off a tail of unchanging keys, or a looping walk freezes for most of every cycle.
		if ( !ranged )
		{
			var active = SomaAnimMath.ActiveEnd( clip.Channels ) - start;
			if ( active >= 0.1f && active < duration - 0.05f ) duration = active;
		}
		if ( duration <= 0f )
		{
			Log.Warning( $"[SOMA] {owner}: clip '{aref.Name}' has no animation data ({clip.Channels.Count} channels, duration {duration})" );
			return false;
		}

		// Match animated nodes in the clip to nodes in the mesh, by name, sid, then id.
		var lookup = new Dictionary<string, DaeNode>();
		var meshNodes = mesh.AllNodes.ToList();
		foreach ( var n in meshNodes ) if ( n.Name is not null ) lookup.TryAdd( n.Name, n );
		foreach ( var n in meshNodes ) if ( n.Sid is not null ) lookup.TryAdd( n.Sid, n );
		foreach ( var n in meshNodes ) if ( n.Id is not null ) lookup.TryAdd( n.Id, n );
		var normLookup = new Dictionary<string, DaeNode>();
		foreach ( var n in meshNodes )
			foreach ( var key in new[] { n.Name, n.Sid, n.Id } )
				if ( Norm( key ) is { Length: > 0 } nk ) normLookup.TryAdd( nk, n );

		var tracks = new Dictionary<DaeNode, (List<TransformOp> BaseOps, List<DaeChannel> Channels)>();
		foreach ( var group in clip.Channels.GroupBy( c => c.NodeId ) )
		{
			clip.NodesById.TryGetValue( group.Key, out var clipNode );
			DaeNode target = null;
			if ( clipNode?.Name is not null ) lookup.TryGetValue( clipNode.Name, out target );
			if ( target is null && clipNode?.Sid is not null ) lookup.TryGetValue( clipNode.Sid, out target );
			if ( target is null ) lookup.TryGetValue( group.Key, out target );
			if ( target is null && Norm( clipNode?.Name ) is { } n1 ) normLookup.TryGetValue( n1, out target );
			if ( target is null && Norm( clipNode?.Sid ) is { } n2 ) normLookup.TryGetValue( n2, out target );
			if ( target is null && Norm( group.Key ) is { } n3 ) normLookup.TryGetValue( n3, out target );
			if ( target is null ) continue;

			// The clip's own transform stack carries the sids its channels target.
			var baseOps = clipNode is not null && clipNode.Ops.Count > 0 ? clipNode.Ops : target.Ops;
			tracks[target] = (baseOps, group.ToList());
		}
		if ( tracks.Count == 0 )
		{
			var clipIds = string.Join( ", ", clip.Channels.Select( c => c.NodeId ).Distinct().Take( 4 ) );
			var meshNames = string.Join( ", ", meshNodes.Select( n => n.Name ?? n.Id ).Take( 4 ) );
			Log.Warning( $"[SOMA] {owner}: clip '{aref.Name}' matched 0 of {clip.Channels.Count} channels. Clip nodes: [{clipIds}] mesh nodes: [{meshNames}]" );
			return false;
		}

		var unitScale = mesh.Meter > 0f && clip.Meter > 0f && MathF.Abs( clip.Meter / mesh.Meter - 1f ) > 0.001f ? clip.Meter / mesh.Meter : 1f;
		var loop = IsLoop( aref.Name );
		var forcedSeamless = false;
		if ( loop && !ranged && !SomaAnimMath.IsSeamless( clip.Channels, start, start + duration ) )
		{
			var period = SomaAnimMath.LoopPeriod( clip.Channels, start, duration );
			if ( period >= 0.2f && period < duration - 0.05f ) { duration = period; forcedSeamless = true; }
		}

		// A loop that ends where it began must not show that pose twice, or it hitches once per cycle.
		var seamless = loop && (forcedSeamless || (ranged ? SomaAnimMath.LoopsBack( clip.Channels, start, start + duration ) : SomaAnimMath.IsSeamless( clip.Channels, start, start + duration )));
		var frames = seamless
			? Math.Max( 2, (int)MathF.Round( duration * SampleRate ) )
			: Math.Max( 2, (int)MathF.Ceiling( duration * SampleRate ) + 1 );
		var step = seamless ? duration / frames : 1f / SampleRate;
		if ( duration < fullDuration ) Log.Info( $"[SOMA] {owner}: clip '{aref.Name}' trimmed from {fullDuration:0.##}s to {duration:0.##}s{(seamless ? " (seamless loop)" : "")}" );
		var reverse = aref.Speed < 0f; // HPL3 plays negative speeds backwards (walk_backwards reuses walk.dae_anim)
		// Speed is applied at playback (SomaNpcAnimator), because HPL3 scales walk/run by the actual move speed.
		var ab = mb.AddAnimation( aref.Name, SampleRate ).WithLooping( loop );

		var world = new Dictionary<DaeNode, NMat>();
		Span<float> buffer = stackalloc float[16];

		for ( int f = 0; f < frames; f++ )
		{
			var elapsed = MathF.Min( f * step, duration );
			var t = start + (reverse ? duration - elapsed : elapsed);
			world.Clear();

			foreach ( var node in meshNodes ) // depth-first: parents before children
			{
				NMat local;
				if ( tracks.TryGetValue( node, out var track ) )
				{
					var ops = track.BaseOps.Select( o => o.Clone() ).ToList();
					foreach ( var ch in track.Channels )
					{
						var stride = Math.Min( ch.Stride, 16 );
						ch.Sample( t, buffer[..stride] );
						var op = ops.FirstOrDefault( o => o.Sid == ch.Sid );
						if ( op is null )
						{
							// Clip animates a whole matrix the mesh doesn't name: replace the stack.
							if ( stride == 16 && ch.Member < 0 )
								ops = new List<TransformOp> { new() { Sid = ch.Sid, Kind = "matrix", Values = buffer[..16].ToArray() } };
							continue;
						}
						if ( ch.Member < 0 )
							for ( int k = 0; k < Math.Min( stride, op.Values.Length ); k++ ) op.Values[k] = buffer[k];
						else if ( ch.Member < op.Values.Length )
							op.Values[ch.Member] = buffer[0];
					}
					local = TransformOp.Compose( ops );
				}
				else local = node.Local;

				// A clip exported in other units than the mesh (centimetres against metres) moves its bones 100 times too far.
				if ( unitScale != 1f ) { local.M41 *= unitScale; local.M42 *= unitScale; local.M43 *= unitScale; }

				world[node] = node.Parent is not null && world.TryGetValue( node.Parent, out var pw ) ? local * pw : local;
			}

			// Bones carry no scale in a model: fold a uniform one (a parent node that turns centimetres into metres)
			// into the positions, and apply the character's mesh offset to the whole posed skeleton.
			var placed = new Dictionary<DaeNode, NMat>( world.Count );
			foreach ( var (node, matrix) in world ) placed[node] = SomaAnimMath.StripScale( matrix ) * offset;

			var pose = new List<Transform>( bones.Count );
			foreach ( var bone in bones )
			{
				var parent = BoneParent( bone, boneIndex );
				var rel = parent is null ? placed[bone] : placed[bone] * Invert( placed[parent] );
				pose.Add( ToTransform( basis.Conj( rel ) ) );
			}
			ab.AddFrame( pose.ToArray() );
		}
		return true;
	}

	static bool IsLoop( string name )
	{
		var n = name.ToLowerInvariant();
		if ( n.Contains( "extra" ) || n.Contains( "eats" ) || n.Contains( "hear" ) || n.Contains( "death" ) ) return false;
		return n.Contains( "dormant" ) || n.Contains( "twitch" ) || n.Contains( "idle" ) || n.Contains( "walk" ) || n.Contains( "run" ) || n.Contains( "loop" ) || n.Contains( "cycle" );
	}

	// ------------------------------------------------------------------ helpers

	static Vector3 V( NVec3 v ) => new( v.X, v.Y, v.Z );

	static NVec3 SafeNormalize( NVec3 v )
	{
		var l = v.Length();
		return l > 1e-8f ? v / l : NVec3.Zero;
	}

	static NMat Invert( NMat m ) => NMat.Invert( m, out var inv ) ? inv : NMat.Identity;

	static Transform ToTransform( NMat m )
	{
		if ( !NMat.Decompose( m, out var scale, out var rot, out var trans ) )
		{
			scale = NVec3.One;
			rot = NQuat.Identity;
			trans = m.Translation;
		}
		rot = NQuat.Normalize( rot );
		return new Transform( V( trans ), new Rotation( rot.X, rot.Y, rot.Z, rot.W ), scale.X );
	}

	static List<Vector3> Subsample( List<Vector3> points, int max )
	{
		if ( points.Count <= max ) return points;
		var step = points.Count / (float)max;
		var r = new List<Vector3>( max );
		for ( float i = 0; i < points.Count; i += step ) r.Add( points[(int)i] );
		return r;
	}

	/// <summary>Rough mass from bounding volume: ~200 kg/m³, clamped to sane prop range.</summary>
	static float EstimateMass( List<Vector3> points )
	{
		var b = BBox.FromPoints( points );
		var s = b.Size / InchesPerMeter;
		return Math.Clamp( s.x * s.y * s.z * 200f, 1f, 500f );
	}
}
