using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NMat = System.Numerics.Matrix4x4;
using NVec2 = System.Numerics.Vector2;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Collada;

// Everything in this file is in raw Collada space, using System.Numerics' row-vector
// convention (a Collada column-vector matrix M is stored transposed). Conversion to
// s&box space happens in SomaModelConverter.

public sealed class TransformOp
{
	public string Sid;
	public string Kind; // matrix | translate | rotate | scale
	public float[] Values;

	public TransformOp Clone() => new() { Sid = Sid, Kind = Kind, Values = Values.ToArray() };

	public NMat ToMatrix()
	{
		var v = Values;
		switch ( Kind )
		{
			case "matrix": return Dae.MatrixFromCollada( v, 0 );
			case "translate": return NMat.CreateTranslation( v[0], v[1], v[2] );
			case "scale": return NMat.CreateScale( v[0], v[1], v[2] );
			case "rotate":
				{
					var axis = new NVec3( v[0], v[1], v[2] );
					if ( axis.LengthSquared() < 1e-12f ) return NMat.Identity;
					return NMat.CreateFromAxisAngle( NVec3.Normalize( axis ), v[3] * MathF.PI / 180f );
				}
			default: return NMat.Identity;
		}
	}

	/// <summary>Compose a Collada transform stack (applied right-to-left in column form).</summary>
	public static NMat Compose( IEnumerable<TransformOp> ops )
	{
		var m = NMat.Identity;
		foreach ( var op in ops )
			m = op.ToMatrix() * m;
		return m;
	}
}

public sealed class DaeInstance
{
	public bool IsController;
	public string Url;
	public Dictionary<string, string> MaterialBinds = new();
}

public sealed class DaeNode
{
	public string Id, Sid, Name;
	public bool IsJoint;
	public DaeNode Parent;
	public List<DaeNode> Children = new();
	public List<TransformOp> Ops = new();
	public List<DaeInstance> Instances = new();

	public string DisplayName => Name ?? Sid ?? Id ?? "node";

	public NMat Local => TransformOp.Compose( Ops );

	public NMat World => Parent is null ? Local : Local * Parent.World;

	public IEnumerable<DaeNode> SelfAndDescendants()
	{
		yield return this;
		foreach ( var c in Children )
			foreach ( var d in c.SelfAndDescendants() )
				yield return d;
	}
}

public sealed class DaePrimitive
{
	public string MaterialSymbol;
	public List<NVec3> Positions = new();
	public List<NVec3> Normals = new();
	public List<NVec2> Uvs = new();
	/// <summary>Index into the geometry's POSITION source, per output vertex (for skin weights).</summary>
	public List<int> PositionIndex = new();
	public List<int> Indices = new();
	public bool HasNormals;
}

public sealed class DaeGeometry
{
	public string Id;
	public List<DaePrimitive> Primitives = new();
}

public sealed class DaeSkin
{
	public string Id;
	public string GeometryId;
	public NMat BindShape = NMat.Identity;
	public List<string> Joints = new();
	public bool JointsAreIds;
	public List<NMat> InverseBind = new();
	/// <summary>Per POSITION index: (joint index, weight).</summary>
	public List<(int Joint, float Weight)[]> Weights = new();
}

public sealed class DaeChannel
{
	public string NodeId;
	public string Sid;
	public int Member = -1; // -1 = whole value
	public float[] Times;
	public float[] Values;
	public int Stride;
	public bool Step;

	public float Duration => Times.Length > 0 ? Times[^1] : 0f;

	/// <summary>Sample the channel at time t into dest (length Stride).</summary>
	public void Sample( float t, Span<float> dest )
	{
		var n = Times.Length;
		if ( n == 0 ) return;

		// Last key at or before t.
		int lo = 0, hi = n - 1, i = -1;
		while ( lo <= hi )
		{
			int mid = (lo + hi) / 2;
			if ( Times[mid] <= t ) { i = mid; lo = mid + 1; }
			else hi = mid - 1;
		}

		if ( i < 0 ) { Copy( 0, dest ); return; }
		if ( i >= n - 1 ) { Copy( n - 1, dest ); return; }

		if ( Step ) { Copy( i, dest ); return; }

		var t0 = Times[i];
		var t1 = Times[i + 1];
		var f = t1 > t0 ? (t - t0) / (t1 - t0) : 0f;
		for ( int k = 0; k < Stride; k++ )
		{
			var a = Values[i * Stride + k];
			var b = Values[(i + 1) * Stride + k];
			dest[k] = a + (b - a) * f;
		}
	}

	void Copy( int key, Span<float> dest )
	{
		for ( int k = 0; k < Stride; k++ )
			dest[k] = Values[key * Stride + k];
	}
}

public sealed class Dae
{
	public float Meter = 1f;

	/// <summary>The clip's start and end time from the scene's FCOLLADA extra, or null if the file has none.</summary>
	public float? SceneStart, SceneEnd;
	public string UpAxis = "Y_UP";
	public List<DaeNode> Roots = new();
	public Dictionary<string, DaeNode> NodesById = new();
	public Dictionary<string, DaeGeometry> Geometries = new();
	public Dictionary<string, DaeSkin> Skins = new();
	/// <summary>Collada material id → diffuse image path (or the material's own name if no texture).</summary>
	public Dictionary<string, string> MaterialImages = new();
	public List<DaeChannel> Channels = new();

	public IEnumerable<DaeNode> AllNodes => Roots.SelectMany( r => r.SelfAndDescendants() );

	public float AnimationStart => Channels.Count == 0 ? 0f : Channels.Where( c => c.Times.Length > 0 ).Select( c => c.Times[0] ).DefaultIfEmpty( 0f ).Min();
	public float AnimationDuration => Channels.Count == 0 ? 0f : Channels.Max( c => c.Duration );

	public static Dae Load( System.IO.Stream stream )
	{
		var doc = XEl.Parse( stream );
		var root = doc.Root;
		var dae = new Dae();

		var asset = Child( root, "asset" );
		if ( asset is not null )
		{
			var unit = Child( asset, "unit" );
			if ( unit?.Attribute( "meter" ) is { } m && float.TryParse( m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var meter ) && meter > 0 )
				dae.Meter = meter;
			var up = Child( asset, "up_axis" );
			if ( up is not null ) dae.UpAxis = up.Value.Trim();
		}

		dae.ReadMaterials( root );
		foreach ( var g in Desc( root, "geometry" ) ) dae.ReadGeometry( g );
		foreach ( var c in Desc( root, "controller" ) ) dae.ReadController( c );
		dae.ReadScene( root );
		dae.RegroupJointNames();
		dae.ReadAnimations( root );

		// FCOLLADA writes the clip's real range in the scene; keys outside it are padding or other takes.
		foreach ( var el in Desc( root, "start_time" ) )
			if ( float.TryParse( el.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var st ) ) { dae.SceneStart = st; break; }
		foreach ( var el in Desc( root, "end_time" ) )
			if ( float.TryParse( el.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var en ) ) { dae.SceneEnd = en; break; }
		return dae;
	}

	/// <summary>
	/// Some exporters write joint names that contain spaces ("Bip001 Pelvis") into a space separated Name_array, which splits every
	/// name in two and throws the skin's joint list out of step with its matrices. Join the pieces back up using the node names.
	/// </summary>
	void RegroupJointNames()
	{
		var known = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var n in AllNodes )
		{
			if ( n.Sid is not null ) known.Add( n.Sid );
			if ( n.Name is not null ) known.Add( n.Name );
			if ( n.Id is not null ) known.Add( n.Id );
		}

		foreach ( var skin in Skins.Values )
		{
			if ( skin.Joints.All( known.Contains ) ) continue;

			var merged = new List<string>();
			for ( var i = 0; i < skin.Joints.Count; )
			{
				var take = 1;
				for ( var len = Math.Min( 6, skin.Joints.Count - i ); len >= 1; len-- )
				{
					if ( !known.Contains( string.Join( ' ', skin.Joints.Skip( i ).Take( len ) ) ) ) continue;
					take = len;
					break;
				}
				merged.Add( string.Join( ' ', skin.Joints.Skip( i ).Take( take ) ) );
				i += take;
			}

			// Only trust it if it now lines up with the inverse bind matrices.
			if ( skin.InverseBind.Count == 0 || merged.Count == skin.InverseBind.Count ) skin.Joints = merged;
		}
	}

	// ---------------------------------------------------------------- materials

	void ReadMaterials( XEl root )
	{
		var images = new Dictionary<string, string>();
		foreach ( var img in Desc( root, "image" ) )
		{
			var id = img.Attribute( "id" )?.Value;
			var init = Desc( img, "init_from" ).FirstOrDefault();
			if ( id is not null && init is not null )
				images[id] = Uri.UnescapeDataString( init.Value.Trim() );
		}

		var effects = new Dictionary<string, string>();
		foreach ( var fx in Desc( root, "effect" ) )
		{
			var id = fx.Attribute( "id" )?.Value;
			if ( id is null ) continue;

			var tex = Desc( fx, "diffuse" ).SelectMany( d => Desc( d, "texture" ) ).FirstOrDefault()
				?? Desc( fx, "texture" ).FirstOrDefault();
			var key = tex?.Attribute( "texture" )?.Value;
			if ( key is null ) continue;

			var imageId = ResolveSampler( fx, key ) ?? key;
			if ( images.TryGetValue( imageId, out var file ) )
				effects[id] = file;
		}

		foreach ( var mat in Desc( root, "material" ) )
		{
			var id = mat.Attribute( "id" )?.Value;
			if ( id is null ) continue;

			var fxUrl = Child( mat, "instance_effect" )?.Attribute( "url" )?.Value?.TrimStart( '#' );
			if ( fxUrl is not null && effects.TryGetValue( fxUrl, out var file ) )
				MaterialImages[id] = file;
			else
				MaterialImages[id] = mat.Attribute( "name" )?.Value ?? id;
		}
	}

	/// <summary>Follow sampler2D → surface → image newparams (Collada 1.4), or sampler → instance_image (1.5).</summary>
	static string ResolveSampler( XEl effect, string sid )
	{
		var param = Desc( effect, "newparam" ).FirstOrDefault( p => p.Attribute( "sid" )?.Value == sid );
		if ( param is null ) return null;

		var sampler = Desc( param, "sampler2D" ).FirstOrDefault();
		if ( sampler is not null )
		{
			var inst = Child( sampler, "instance_image" )?.Attribute( "url" )?.Value;
			if ( inst is not null ) return inst.TrimStart( '#' );

			var surfaceSid = Child( sampler, "source" )?.Value.Trim();
			if ( surfaceSid is not null ) return ResolveSampler( effect, surfaceSid );
		}

		var surface = Desc( param, "surface" ).FirstOrDefault();
		return surface is null ? null : Desc( surface, "init_from" ).FirstOrDefault()?.Value.Trim();
	}

	// ---------------------------------------------------------------- geometry

	sealed class Source
	{
		public float[] Floats;
		public string[] Names;
		public bool NamesAreIds;
		public int Stride = 1;
	}

	static Dictionary<string, Source> ReadSources( XEl parent )
	{
		var map = new Dictionary<string, Source>();
		foreach ( var s in parent.Elements().Where( e => e.Name == "source" ) )
		{
			var id = s.Attribute( "id" )?.Value;
			if ( id is null ) continue;

			var src = new Source();
			var fa = Child( s, "float_array" );
			var na = Child( s, "Name_array" );
			var ia = Child( s, "IDREF_array" );
			if ( fa is not null ) src.Floats = Floats( fa.Value );
			else if ( na is not null ) src.Names = Words( na.Value );
			else if ( ia is not null ) { src.Names = Words( ia.Value ); src.NamesAreIds = true; }

			var acc = Desc( s, "accessor" ).FirstOrDefault();
			if ( acc?.Attribute( "stride" ) is { } st ) src.Stride = Math.Max( 1, int.Parse( st.Value, CultureInfo.InvariantCulture ) );

			map[id] = src;
		}
		return map;
	}

	void ReadGeometry( XEl g )
	{
		var mesh = Child( g, "mesh" );
		var id = g.Attribute( "id" )?.Value;
		if ( mesh is null || id is null ) return;

		var sources = ReadSources( mesh );

		// <vertices> can carry POSITION (and occasionally NORMAL/TEXCOORD).
		var vertInputs = new Dictionary<string, string>();
		var vertsEl = Child( mesh, "vertices" );
		string vertsId = vertsEl?.Attribute( "id" )?.Value;
		if ( vertsEl is not null )
			foreach ( var inp in vertsEl.Elements().Where( e => e.Name == "input" ) )
				vertInputs[inp.Attribute( "semantic" )!.Value] = inp.Attribute( "source" )!.Value.TrimStart( '#' );

		var geo = new DaeGeometry { Id = id };

		foreach ( var prim in mesh.Elements() )
		{
			var kind = prim.Name;
			if ( kind != "triangles" && kind != "polylist" && kind != "polygons" ) continue;

			var inputs = prim.Elements().Where( e => e.Name == "input" ).ToList();
			if ( inputs.Count == 0 ) continue;
			int stride = inputs.Max( i => int.Parse( i.Attribute( "offset" )?.Value ?? "0", CultureInfo.InvariantCulture ) ) + 1;

			int posOff = -1, nrmOff = -1, uvOff = -1;
			Source posSrc = null, nrmSrc = null, uvSrc = null;
			int bestUvSet = int.MaxValue;

			foreach ( var inp in inputs )
			{
				var sem = inp.Attribute( "semantic" )?.Value;
				var off = int.Parse( inp.Attribute( "offset" )?.Value ?? "0", CultureInfo.InvariantCulture );
				var srcId = inp.Attribute( "source" )?.Value?.TrimStart( '#' );

				if ( sem == "VERTEX" && srcId == vertsId )
				{
					posOff = off;
					if ( vertInputs.TryGetValue( "POSITION", out var p ) ) sources.TryGetValue( p, out posSrc );
					if ( vertInputs.TryGetValue( "NORMAL", out var n ) && nrmSrc is null ) { sources.TryGetValue( n, out nrmSrc ); nrmOff = off; }
					if ( vertInputs.TryGetValue( "TEXCOORD", out var t ) && uvSrc is null ) { sources.TryGetValue( t, out uvSrc ); uvOff = off; }
				}
				else if ( sem == "NORMAL" && srcId is not null )
				{
					sources.TryGetValue( srcId, out nrmSrc ); nrmOff = off;
				}
				else if ( sem == "TEXCOORD" && srcId is not null )
				{
					var set = int.Parse( inp.Attribute( "set" )?.Value ?? "0", CultureInfo.InvariantCulture );
					if ( set < bestUvSet ) { bestUvSet = set; sources.TryGetValue( srcId, out uvSrc ); uvOff = off; }
				}
			}

			if ( posOff < 0 || posSrc?.Floats is null ) continue;

			// Gather polygons as lists of index tuples.
			var polys = new List<int[]>();
			if ( kind == "triangles" )
			{
				var p = Ints( Child( prim, "p" )?.Value );
				for ( int i = 0; i + 3 * stride <= p.Length; i += 3 * stride )
					polys.Add( p[i..(i + 3 * stride)] );
			}
			else if ( kind == "polylist" )
			{
				var vcount = Ints( Child( prim, "vcount" )?.Value );
				var p = Ints( Child( prim, "p" )?.Value );
				int cursor = 0;
				foreach ( var vc in vcount )
				{
					var len = vc * stride;
					if ( cursor + len > p.Length ) break;
					polys.Add( p[cursor..(cursor + len)] );
					cursor += len;
				}
			}
			else
			{
				foreach ( var pe in prim.Elements().Where( e => e.Name == "p" ) )
					polys.Add( Ints( pe.Value ) );
			}

			var dp = new DaePrimitive
			{
				MaterialSymbol = prim.Attribute( "material" )?.Value,
				HasNormals = nrmSrc?.Floats is not null,
			};
			var dedupe = new Dictionary<(int, int, int), int>();

			int Emit( int[] poly, int corner )
			{
				var b = corner * stride;
				int pi = poly[b + posOff];
				int ni = nrmOff >= 0 ? poly[b + nrmOff] : -1;
				int ti = uvOff >= 0 ? poly[b + uvOff] : -1;
				var key = (pi, ni, ti);
				if ( dedupe.TryGetValue( key, out var existing ) ) return existing;

				var idx = dp.Positions.Count;
				dp.Positions.Add( Vec3( posSrc, pi ) );
				dp.Normals.Add( dp.HasNormals && ni >= 0 ? Vec3( nrmSrc, ni ) : NVec3.Zero );
				if ( uvSrc?.Floats is not null && ti >= 0 )
				{
					var u = uvSrc.Floats[ti * uvSrc.Stride];
					var v = uvSrc.Floats[ti * uvSrc.Stride + 1];
					dp.Uvs.Add( new NVec2( u, 1f - v ) ); // Collada is bottom-left origin
				}
				else dp.Uvs.Add( NVec2.Zero );
				dp.PositionIndex.Add( pi );
				dedupe[key] = idx;
				return idx;
			}

			foreach ( var poly in polys )
			{
				int corners = poly.Length / stride;
				if ( corners < 3 ) continue;
				int a = Emit( poly, 0 );
				for ( int c = 1; c + 1 < corners; c++ )
				{
					dp.Indices.Add( a );
					dp.Indices.Add( Emit( poly, c ) );
					dp.Indices.Add( Emit( poly, c + 1 ) );
				}
			}

			if ( dp.Indices.Count > 0 )
				geo.Primitives.Add( dp );
		}

		Geometries[id] = geo;
	}

	// ---------------------------------------------------------------- skins

	void ReadController( XEl c )
	{
		var id = c.Attribute( "id" )?.Value;
		var skinEl = Child( c, "skin" );
		if ( id is null || skinEl is null ) return;

		var skin = new DaeSkin { Id = id, GeometryId = skinEl.Attribute( "source" )?.Value?.TrimStart( '#' ) };
		var bsm = Child( skinEl, "bind_shape_matrix" );
		if ( bsm is not null ) skin.BindShape = MatrixFromCollada( Floats( bsm.Value ), 0 );

		var sources = ReadSources( skinEl );

		var jointsEl = Child( skinEl, "joints" );
		if ( jointsEl is not null )
		{
			foreach ( var inp in jointsEl.Elements().Where( e => e.Name == "input" ) )
			{
				var sem = inp.Attribute( "semantic" )?.Value;
				if ( !sources.TryGetValue( inp.Attribute( "source" )?.Value?.TrimStart( '#' ) ?? "", out var src ) ) continue;
				if ( sem == "JOINT" && src.Names is not null ) { skin.Joints.AddRange( src.Names ); skin.JointsAreIds = src.NamesAreIds; }
				else if ( sem == "INV_BIND_MATRIX" && src.Floats is not null )
					for ( int i = 0; i + 16 <= src.Floats.Length; i += 16 )
						skin.InverseBind.Add( MatrixFromCollada( src.Floats, i ) );
			}
		}

		var vw = Child( skinEl, "vertex_weights" );
		if ( vw is not null )
		{
			int jointOff = 0, weightOff = 1;
			float[] weights = Array.Empty<float>();
			var inputs = vw.Elements().Where( e => e.Name == "input" ).ToList();
			foreach ( var inp in inputs )
			{
				var off = int.Parse( inp.Attribute( "offset" )?.Value ?? "0", CultureInfo.InvariantCulture );
				var sem = inp.Attribute( "semantic" )?.Value;
				if ( sem == "JOINT" ) jointOff = off;
				else if ( sem == "WEIGHT" )
				{
					weightOff = off;
					if ( sources.TryGetValue( inp.Attribute( "source" )?.Value?.TrimStart( '#' ) ?? "", out var ws ) && ws.Floats is not null )
						weights = ws.Floats;
				}
			}

			int stride = inputs.Count == 0 ? 2 : inputs.Max( i => int.Parse( i.Attribute( "offset" )?.Value ?? "0", CultureInfo.InvariantCulture ) ) + 1;
			var vcount = Ints( Child( vw, "vcount" )?.Value );
			var v = Ints( Child( vw, "v" )?.Value );
			int cursor = 0;
			foreach ( var n in vcount )
			{
				var list = new (int, float)[n];
				for ( int k = 0; k < n; k++ )
				{
					var b = cursor + k * stride;
					if ( b + stride > v.Length ) break;
					int j = v[b + jointOff];
					int w = v[b + weightOff];
					list[k] = (j, w >= 0 && w < weights.Length ? weights[w] : 0f);
				}
				skin.Weights.Add( list );
				cursor += n * stride;
			}
		}

		Skins[id] = skin;
	}

	// ---------------------------------------------------------------- scene

	void ReadScene( XEl root )
	{
		var sceneUrl = Desc( root, "instance_visual_scene" ).FirstOrDefault()?.Attribute( "url" )?.Value?.TrimStart( '#' );
		var scenes = Desc( root, "visual_scene" ).ToList();
		var scene = scenes.FirstOrDefault( s => s.Attribute( "id" )?.Value == sceneUrl ) ?? scenes.FirstOrDefault();
		if ( scene is null ) return;

		foreach ( var n in scene.Elements().Where( e => e.Name == "node" ) )
			Roots.Add( ReadNode( n, null ) );
	}

	DaeNode ReadNode( XEl el, DaeNode parent )
	{
		var node = new DaeNode
		{
			Id = el.Attribute( "id" )?.Value,
			Sid = el.Attribute( "sid" )?.Value,
			Name = el.Attribute( "name" )?.Value,
			IsJoint = el.Attribute( "type" )?.Value == "JOINT",
			Parent = parent,
		};
		if ( node.Id is not null ) NodesById.TryAdd( node.Id, node );

		foreach ( var c in el.Elements() )
		{
			var name = c.Name;
			switch ( name )
			{
				case "matrix":
				case "translate":
				case "rotate":
				case "scale":
					node.Ops.Add( new TransformOp { Sid = c.Attribute( "sid" )?.Value, Kind = name, Values = Floats( c.Value ) } );
					break;

				case "instance_geometry":
				case "instance_controller":
					{
						var inst = new DaeInstance { IsController = name == "instance_controller", Url = c.Attribute( "url" )?.Value?.TrimStart( '#' ) };
						foreach ( var im in Desc( c, "instance_material" ) )
						{
							var sym = im.Attribute( "symbol" )?.Value;
							var target = im.Attribute( "target" )?.Value?.TrimStart( '#' );
							if ( sym is not null && target is not null ) inst.MaterialBinds[sym] = target;
						}
						node.Instances.Add( inst );
						break;
					}

				case "node":
					node.Children.Add( ReadNode( c, node ) );
					break;
			}
		}

		return node;
	}

	/// <summary>Find a skin joint by the name stored in the controller (sid, or id for IDREF arrays).</summary>
	public DaeNode FindJoint( string name, bool isId )
	{
		if ( isId && NodesById.TryGetValue( name, out var byId ) ) return byId;
		return AllNodes.FirstOrDefault( n => n.Sid == name )
			?? AllNodes.FirstOrDefault( n => n.Name == name )
			?? (NodesById.TryGetValue( name, out var any ) ? any : null);
	}

	// ---------------------------------------------------------------- animations

	void ReadAnimations( XEl root )
	{
		foreach ( var anim in Desc( root, "animation" ) )
		{
			var channels = anim.Elements().Where( e => e.Name == "channel" ).ToList();
			if ( channels.Count == 0 ) continue;

			var sources = ReadSources( anim );
			var samplers = anim.Elements().Where( e => e.Name == "sampler" ).ToDictionary( s => s.Attribute( "id" )?.Value ?? "", s => s );

			foreach ( var ch in channels )
			{
				var target = ch.Attribute( "target" )?.Value;
				var samplerId = ch.Attribute( "source" )?.Value?.TrimStart( '#' );
				if ( target is null || samplerId is null || !samplers.TryGetValue( samplerId, out var sampler ) ) continue;

				Source input = null, output = null, interp = null;
				foreach ( var inp in sampler.Elements().Where( e => e.Name == "input" ) )
				{
					sources.TryGetValue( inp.Attribute( "source" )?.Value?.TrimStart( '#' ) ?? "", out var s );
					switch ( inp.Attribute( "semantic" )?.Value )
					{
						case "INPUT": input = s; break;
						case "OUTPUT": output = s; break;
						case "INTERPOLATION": interp = s; break;
					}
				}
				if ( input?.Floats is null || output?.Floats is null || input.Floats.Length == 0 ) continue;

				// target = "nodeId/sid", "nodeId/sid.MEMBER" or "nodeId/sid(i)(j)"
				var slash = target.IndexOf( '/' );
				if ( slash < 0 ) continue;
				var nodeId = target[..slash];
				var rest = target[(slash + 1)..];
				if ( rest.Contains( '(' ) ) continue; // single matrix element addressing: rare, unsupported

				int member = -1;
				var dot = rest.IndexOf( '.' );
				if ( dot >= 0 )
				{
					member = rest[(dot + 1)..].ToUpperInvariant() switch
					{
						"X" => 0, "Y" => 1, "Z" => 2, "ANGLE" => 3, "W" => 3,
						_ => -2,
					};
					rest = rest[..dot];
					if ( member == -2 ) continue;
				}

				var count = input.Floats.Length;
				var stride = Math.Max( 1, output.Floats.Length / count );
				Channels.Add( new DaeChannel
				{
					NodeId = nodeId,
					Sid = rest,
					Member = member,
					Times = input.Floats,
					Values = output.Floats,
					Stride = stride,
					Step = interp?.Names?.All( n => n == "STEP" ) == true,
				} );
			}
		}
	}

	// ---------------------------------------------------------------- helpers

	internal static XEl Child( XEl e, string name ) => e.Elements().FirstOrDefault( x => x.Name == name );
	internal static IEnumerable<XEl> Desc( XEl e, string name ) => e.Descendants().Where( x => x.Name == name );

	static readonly char[] Ws = { ' ', '\n', '\r', '\t' };

	internal static string[] Words( string s ) => (s ?? "").Split( Ws, StringSplitOptions.RemoveEmptyEntries );

	internal static float[] Floats( string s )
	{
		var w = Words( s );
		var r = new float[w.Length];
		for ( int i = 0; i < w.Length; i++ )
			float.TryParse( w[i], NumberStyles.Float, CultureInfo.InvariantCulture, out r[i] );
		return r;
	}

	internal static int[] Ints( string s )
	{
		var w = Words( s );
		var r = new int[w.Length];
		for ( int i = 0; i < w.Length; i++ )
			int.TryParse( w[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out r[i] );
		return r;
	}

	static NVec3 Vec3( Source s, int i )
	{
		var b = i * s.Stride;
		return b + 2 < s.Floats.Length ? new NVec3( s.Floats[b], s.Floats[b + 1], s.Floats[b + 2] ) : NVec3.Zero;
	}

	/// <summary>Collada lists matrices row-major for column vectors; System.Numerics wants the transpose.</summary>
	public static NMat MatrixFromCollada( float[] a, int o )
	{
		if ( a.Length < o + 16 ) return NMat.Identity;
		return new NMat(
			a[o + 0], a[o + 4], a[o + 8], a[o + 12],
			a[o + 1], a[o + 5], a[o + 9], a[o + 13],
			a[o + 2], a[o + 6], a[o + 10], a[o + 14],
			a[o + 3], a[o + 7], a[o + 11], a[o + 15] );
	}
}
