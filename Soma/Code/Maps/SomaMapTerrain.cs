using System;
using NVec2 = System.Numerics.Vector2;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Maps;

/// <summary>
/// HPL3 terrain: a square 24 bit height map (blue is the low byte), centred on the map origin, one pixel per UnitSize metres.
/// Built as chunks so each gets its own collision and can be culled. No s&amp;box types in here, so it can be tested on its own.
/// </summary>
sealed class SomaMapTerrain
{
	public sealed class Chunk
	{
		public SomaMapMesh Ground = new(); // flat enough to walk on
		public SomaMapMesh Cliff = new();  // steep, gets the rock material
	}

	public string BaseMaterial = "";
	public string CliffMaterial = "";
	public float BaseTile = 0.25f;
	public float CliffTile = 0.5f;

	/// <summary>Height map pixels per grid cell. 2 keeps a 1024 map at about half a million triangles.</summary>
	public int Step = 2;
	public int ChunkCells = 64;
	/// <summary>Cliffs start where the surface is steeper than this (normal.Y, 1 is flat).</summary>
	public float CliffNormalY = 0.72f;

	public float[,] Heights; // [row, column] in metres
	public int Size;
	public float Unit = 1f;

	public static SomaMapTerrain Load( XEl terrainTrack, byte[] heightmap )
	{
		var t = terrainTrack?.Descendants().FirstOrDefault( e => e.Name == "Terrain" );
		if ( t == null || heightmap == null || heightmap.Length < 128 ) return null;

		string Att( XEl e, string n ) => e.Attribute( n )?.Value;

		var size = (int)SomaMap.ParseFloat( Att( t, "HeightMapSize" ), 0f );
		var maxHeight = SomaMap.ParseFloat( Att( t, "MaxHeight" ), 0f );
		var result = new SomaMapTerrain
		{
			Size = size,
			Unit = SomaMap.ParseFloat( Att( t, "UnitSize" ), 1f ),
			BaseMaterial = Att( t, "BaseMaterialFile" ) ?? "",
			BaseTile = SomaMap.ParseFloat( Att( t, "BaseMaterialTileAmount" ), 0.25f ),
		};

		// First blend layer's last two materials are the rock ones, the last is the steepest.
		var layer = t.Descendants().FirstOrDefault( e => e.Name == "BlendLayer" );
		var materials = layer?.Elements().Where( e => e.Name == "Material" ).ToList();
		if ( materials is { Count: > 0 } )
		{
			var rock = materials[^1];
			result.CliffMaterial = Att( rock, "File" ) ?? "";
			result.CliffTile = SomaMap.ParseFloat( Att( rock, "TileAmount" ), 0.5f );
		}

		var width = BitConverter.ToInt32( heightmap, 16 );
		var height = BitConverter.ToInt32( heightmap, 12 );
		var bits = BitConverter.ToInt32( heightmap, 88 );
		if ( size <= 1 || width != size || height != size || bits is not (24 or 32) ) return null;

		var stride = bits / 8;
		if ( heightmap.Length < 128 + size * size * stride ) return null;

		result.Heights = new float[size, size];
		for ( var row = 0; row < size; row++ )
		for ( var col = 0; col < size; col++ )
		{
			var at = 128 + (row * size + col) * stride;
			var value = heightmap[at + 2] << 16 | heightmap[at + 1] << 8 | heightmap[at];
			result.Heights[row, col] = value / 16777215f * maxHeight;
		}

		return result;
	}

	float Sample( int row, int col ) => Heights[Math.Clamp( row, 0, Size - 1 ), Math.Clamp( col, 0, Size - 1 )];

	/// <summary>HPL space position of a height map pixel. Pixel (0,0) sits half the map from the origin.</summary>
	NVec3 Point( int row, int col ) => new( (col - Size / 2) * Unit, Heights[row, col], (row - Size / 2) * Unit );

	NVec3 Normal( int row, int col )
	{
		var s = Step;
		var dx = Sample( row, col + s ) - Sample( row, col - s );
		var dz = Sample( row + s, col ) - Sample( row - s, col );
		return NVec3.Normalize( new NVec3( -dx, 2f * s * Unit, -dz ) );
	}

	public IEnumerable<Chunk> Build()
	{
		var cells = (Size - 1) / Step;
		for ( var cz = 0; cz < cells; cz += ChunkCells )
		for ( var cx = 0; cx < cells; cx += ChunkCells )
			yield return BuildChunk( cz, cx, Math.Min( ChunkCells, cells - cz ), Math.Min( ChunkCells, cells - cx ) );
	}

	Chunk BuildChunk( int cellRow, int cellCol, int rows, int cols )
	{
		var chunk = new Chunk();
		var width = cols + 1;
		var verts = new (NVec3 Position, NVec3 Normal, NVec3 Hpl)[(rows + 1) * width];

		for ( var r = 0; r <= rows; r++ )
		for ( var c = 0; c <= cols; c++ )
		{
			var row = Math.Min( (cellRow + r) * Step, Size - 1 );
			var col = Math.Min( (cellCol + c) * Step, Size - 1 );
			var hpl = Point( row, col );
			verts[r * width + c] = (SomaSpace.Position( hpl ), SomaSpace.Direction( Normal( row, col ) ), hpl);
		}

		var ground = new Dictionary<int, int>();
		var cliff = new Dictionary<int, int>();

		int Use( SomaMapMesh mesh, Dictionary<int, int> map, int index, float tile )
		{
			if ( map.TryGetValue( index, out var known ) ) return known;
			var v = verts[index];
			var tangent = SomaSpace.Direction( NVec3.UnitX );
			return map[index] = mesh.AddVertex( v.Position, v.Normal, tangent, new NVec2( v.Hpl.X * tile, v.Hpl.Z * tile ) );
		}

		for ( var r = 0; r < rows; r++ )
		for ( var c = 0; c < cols; c++ )
		{
			var a = r * width + c;
			var b = a + 1;
			var d = a + width;
			var e = d + 1;
			// Split along the diagonal that follows the surface less steeply, which avoids spikes.
			foreach ( var tri in new[] { (a, d, b), (b, d, e) })
			{
				var n = HplNormalY( verts[tri.Item1].Hpl, verts[tri.Item2].Hpl, verts[tri.Item3].Hpl );
				var steep = n < CliffNormalY && CliffMaterial.Length > 0;
				var mesh = steep ? chunk.Cliff : chunk.Ground;
				var map = steep ? cliff : ground;
				var tile = steep ? CliffTile : BaseTile;
				mesh.AddTriangle( Use( mesh, map, tri.Item1, tile ), Use( mesh, map, tri.Item2, tile ), Use( mesh, map, tri.Item3, tile ) );
			}
		}

		return chunk;
	}

	static float HplNormalY( NVec3 a, NVec3 b, NVec3 c )
	{
		var n = NVec3.Cross( b - a, c - a );
		var length = n.Length();
		return length > 0f ? MathF.Abs( n.Y ) / length : 1f;
	}
}
