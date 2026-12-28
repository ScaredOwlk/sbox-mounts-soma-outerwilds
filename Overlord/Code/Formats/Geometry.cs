using System;
using System.Collections.Generic;
using System.IO;

namespace OverlordMount.Formats;

public struct VertexData
{
	public V3 Position, Normal;
	public V2 Uv;
	public float Tx, Ty, Tz, Tw;
	public byte B0, B1, B2;
	public float W0, W1, W2;
}

public sealed class MeshData
{
	public VertexData[] Vertices;
	public int[] Indices; // triangle list, clockwise seen from outside
	public readonly List<M4> InverseBind = new();
	public M4 Placement;
	public bool Skinned;
	public string Material = "";
}

public sealed record BoneData( string Name, M4 Local, Q Rotation, V3 Translation, int SkinId, int Parent );

public sealed record Slot( string Mesh, string Material, int[] SkinIds );

public sealed class ModelData
{
	public readonly List<Slot> Slots = new();
	public BoneData[] Bones = Array.Empty<BoneData>();
	public readonly List<string> Animations = new();
}

public sealed class TrackData
{
	public string Bone;
	public float FramesPerUs;
	public readonly List<(uint Time, V3 Value)> Positions = new();
	public readonly List<Q> Rotations = new();
}

public sealed class ClipData
{
	public float? Fps;
	public ulong DurationUs;
	public readonly List<TrackData> Tracks = new();
}

public static class Geometry
{
	public static ModelData Model( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var model = new ModelData();
		var refs = new List<(string Mesh, string Material)>();
		var maps = new List<int[]>();
		if ( f.Find( 30 ) is { } meshes )
			foreach ( var (_, r, _) in s.Wrapped( meshes ) )
				refs.Add( (s.Str( s.List( r.Find( 31 ) )?.Find( 20 ) ), s.Str( s.List( r.Find( 33 ) )?.Find( 20 ) )) );
		if ( f.Find( 35 ) is { } palettes )
			foreach ( var (_, r, _) in s.Wrapped( palettes ) )
			{
				var ids = r.Find( 23 ) is { } e ? new int[e.Size / 4] : Array.Empty<int>();
				if ( r.Find( 23 ) is { } data )
					for ( int i = 0; i < ids.Length; i++ ) ids[i] = s.I32( data.Start + i * 4 );
				maps.Add( ids );
			}
		for ( int i = 0; i < refs.Count; i++ )
			model.Slots.Add( new( refs[i].Mesh, refs[i].Material, i < maps.Count ? maps[i] : Array.Empty<int>() ) );

		if ( s.List( f.Find( 33 ) ) is { } skeleton && skeleton.Find( 22 ) is { } bones )
		{
			var r = new BinaryReader( new MemoryStream( s.Bytes( bones ) ) );
			var list = new BoneData[bones.Size / 144];
			for ( int i = 0; i < list.Length; i++ )
			{
				var name = Name( r, 32 );
				var local = Matrix( r );
				var q = new Q( r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle() );
				var t = Vec3( r );
				int skin = r.ReadInt32(), parent = r.ReadInt32();
				r.BaseStream.Position += 12;
				if ( parent < -1 || parent >= i ) throw new InvalidDataException( "Bad bone parent" );
				list[i] = new( name, local, q, t, skin, parent );
			}
			model.Bones = list;
		}

		if ( f.Find( 36 ) is { } links && s.List( links ) is { } pairs )
			Links( s, pairs, asset, model.Animations );
		return model;
	}

	// The animation links are {20 chunk, 21 name} pairs, directly or one list further down.
	static void Links( Source s, ListNode list, Asset owner, List<string> found, int depth = 0 )
	{
		foreach ( var e in list.Entries )
		{
			if ( e.Id == 20 && s.Str( e ) is { Length: > 0 } chunk && chunk.Contains( "ANIM" ) )
				found.Add( Library.Qualify( chunk, owner.Chunk ) );
			else if ( depth < 3 && e.Size > 4 && s.List( e ) is { } child )
				Links( s, child, owner, found, depth + 1 );
		}
	}

	public static MeshData Mesh( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var parts = s.List( f.Find( 1 ) ) ?? throw new InvalidDataException( "Mesh without geometry" );
		var mesh = new MeshData();
		Vertices( s, parts.Find( 11 ) ?? throw new InvalidDataException( "Mesh without vertices" ), mesh );

		// Overlord II keeps a triangle strip in item 21 and leaves item 10 as a stub.
		bool strip = false;
		var index = s.List( parts.Find( 10 ) );
		if ( index?.Find( 22 ) is null )
		{
			index = s.List( parts.Find( 21 ) );
			strip = true;
		}
		if ( index?.Find( 21 ) is not { } count || index.Find( 22 ) is not { } data )
			throw new InvalidDataException( "Mesh without indices" );
		int n = s.Int( count );
		if ( n < 0 || n * 2L != data.Size ) throw new InvalidDataException( "Index count mismatch" );
		var raw = s.Bytes( data );
		var stored = new int[n];
		for ( int i = 0; i < n; i++ )
		{
			stored[i] = BitConverter.ToUInt16( raw, i * 2 );
			if ( stored[i] >= mesh.Vertices.Length ) throw new InvalidDataException( "Index out of range" );
		}
		mesh.Indices = strip ? Unstrip( stored ) : stored;

		int? attach = null;
		var nodes = new List<(M4 Matrix, int Parent)>();
		if ( s.List( parts.Find( 13 ) ) is { } skin )
		{
			if ( skin.Find( 23 ) is { Size: 4 } a ) attach = s.Int( a );
			if ( skin.Find( 22 ) is { } nodeData )
			{
				var r = new BinaryReader( new MemoryStream( s.Bytes( nodeData ) ) );
				for ( int i = 0; i < nodeData.Size / 160; i++ )
				{
					r.BaseStream.Position = i * 160 + 32;
					var m = Matrix( r );
					r.BaseStream.Position = i * 160 + 32 + 64 + 40 + 8;
					nodes.Add( (m, r.ReadInt32()) );
				}
			}
			if ( s.List( skin.Find( 24 ) )?.Find( 22 ) is { } matrices )
			{
				var r = new BinaryReader( new MemoryStream( s.Bytes( matrices ) ) );
				for ( int i = 0; i < matrices.Size / 64; i++ ) mesh.InverseBind.Add( Matrix( r ) );
			}
		}
		if ( nodes.Count == 0 ) mesh.Placement = mesh.Skinned ? M4.SkinToGame() : M4.Identity;
		else
		{
			var m = M4.Identity;
			for ( int at = attach ?? -1, steps = 0; at >= 0 && at < nodes.Count && steps < nodes.Count; steps++ )
			{
				m *= nodes[at].Matrix;
				at = nodes[at].Parent;
			}
			mesh.Placement = m;
		}
		if ( s.List( parts.Find( 18 ) ) is { } material )
			mesh.Material = Library.Qualify( s.Str( material.Find( 20 ) ), asset.Chunk );
		return mesh;
	}

	/// <summary>A strip stitched with repeated indices into a list; odd triangles swap two corners.</summary>
	public static int[] Unstrip( int[] strip )
	{
		var list = new List<int>( strip.Length * 3 );
		for ( int i = 0; i + 2 < strip.Length; i++ )
		{
			int a = strip[i], b = strip[i + 1], c = strip[i + 2];
			if ( a == b || b == c || a == c ) continue;
			list.Add( a );
			list.Add( i % 2 == 0 ? b : c );
			list.Add( i % 2 == 0 ? c : b );
		}
		return list.ToArray();
	}

	static void Vertices( Source s, Entry block, MeshData mesh )
	{
		var list = s.List( block ) ?? throw new InvalidDataException( "Bad vertex block" );
		var declaration = s.List( list.Find( 20 ) );
		if ( declaration?.Find( 23 ) is not { } elements || list.Find( 21 ) is not { } count || list.Find( 22 ) is not { } data )
			throw new InvalidDataException( "Incomplete vertex block" );
		var layout = new List<(int Index, int Usage, int Offset)>();
		var bytes = s.Bytes( elements );
		int stride = 0, weights = 0, bones = 0;
		for ( int i = 0; i + 3 < bytes.Length; i += 4 )
		{
			int size = bytes[i + 3] switch { 1 => 8, 2 => 12, 3 => 16, 4 or 7 => 1, 15 => 4, _ => throw new InvalidDataException( $"Vertex type {bytes[i + 3]}" ) };
			layout.Add( (bytes[i], bytes[i + 2], stride) );
			if ( bytes[i + 2] == 10 ) weights++;
			if ( bytes[i + 2] == 11 ) bones++;
			stride += size;
		}
		int n = s.Int( count );
		if ( n < 0 || stride == 0 || (long)n * stride != data.Size ) throw new InvalidDataException( "Vertex buffer mismatch" );
		var raw = s.Bytes( data );
		mesh.Skinned = bones > 0;
		mesh.Vertices = new VertexData[n];
		float F( int at ) => BitConverter.ToSingle( raw, at );
		for ( int i = 0; i < n; i++ )
		{
			var v = new VertexData { W0 = bones > 0 ? 0 : 1 };
			foreach ( var (index, usage, offset) in layout )
			{
				int at = i * stride + offset;
				switch ( usage )
				{
					case 1 when index == 0: v.Position = new( F( at ), F( at + 4 ), F( at + 8 ) ); break;
					case 4 when index == 0: v.Normal = new( F( at ), F( at + 4 ), F( at + 8 ) ); break;
					case 5 when index == 0: v.Uv = new( F( at ), F( at + 4 ) ); break;
					case 9 when index == 0: v.Tx = F( at ); v.Ty = F( at + 4 ); v.Tz = F( at + 8 ); v.Tw = F( at + 12 ); break;
					case 10 when index == 0: v.W0 = raw[at] / 255f; break;
					case 10 when index == 1: v.W1 = raw[at] / 255f; break;
					case 11 when index == 0: v.B0 = raw[at]; break;
					case 11 when index == 1: v.B1 = raw[at]; break;
					case 11 when index == 2: v.B2 = raw[at]; break;
				}
			}
			// The last weight is not stored.
			if ( weights < bones )
			{
				float rest = MathF.Max( 0, 1 - v.W0 - v.W1 );
				if ( weights == 0 ) v.W0 = rest;
				else if ( weights == 1 ) v.W1 = rest;
				else v.W2 = rest;
			}
			mesh.Vertices[i] = v;
		}
	}

	public static ClipData Clip( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var clip = new ClipData();
		if ( f.Find( 30 ) is { Size: >= 4 } fps ) clip.Fps = s.Float( fps );
		if ( f.Find( 31 ) is { Size: >= 8 } duration ) clip.DurationUs = BitConverter.ToUInt64( s.Read( duration.Start, 8 ), 0 );
		if ( s.List( f.Find( 1 ) )?.Find( 10 ) is not { } wrapped ) return clip;
		foreach ( var (_, t, _) in s.Wrapped( wrapped ) )
		{
			var track = new TrackData { Bone = s.Str( t.Find( 20 ) ) };
			foreach ( uint id in new uint[] { 22, 23, 24, 25 } )
				if ( s.List( t.Find( id ) )?.Find( 20 ) is { Size: >= 4 } scale )
				{
					track.FramesPerUs = s.Float( scale );
					break;
				}
			Positions( s, s.List( t.Find( 24 ) ), track );
			Rotations( s, s.List( s.List( t.Find( 25 ) )?.Find( 21 ) ), track );
			clip.Tracks.Add( track );
		}
		return clip;
	}

	static void Positions( Source s, ListNode list, TrackData track )
	{
		if ( list?.Find( 22 ) is not { } data ) return;
		var raw = s.Bytes( data );
		for ( int at = 0; at + 16 <= raw.Length; at += 16 )
			track.Positions.Add( (BitConverter.ToUInt32( raw, at ),
				new V3( BitConverter.ToSingle( raw, at + 4 ), BitConverter.ToSingle( raw, at + 8 ), BitConverter.ToSingle( raw, at + 12 ) )) );
	}

	static void Rotations( Source s, ListNode block, TrackData track )
	{
		if ( block is null ) return;
		if ( block.Find( 31 ) is { } four ) // Overlord II: x, y, z, w
		{
			var raw = s.Bytes( four );
			for ( int at = 0; at + 8 <= raw.Length; at += 8 )
			{
				float C( int i ) => BitConverter.ToInt16( raw, at + i * 2 ) / 32767f;
				float x = C( 0 ), y = C( 1 ), z = C( 2 ), w = C( 3 ), length = MathF.Sqrt( x * x + y * y + z * z + w * w );
				track.Rotations.Add( length > 1e-6f ? new( x / length, y / length, z / length, w / length ) : Q.Identity );
			}
		}
		else if ( block.Find( 23 ) is { } three && block.Find( 24 ) is { } signs )
		{
			var raw = s.Bytes( three );
			var bits = s.Bytes( signs );
			for ( int i = 0; i * 6 + 6 <= raw.Length && i / 8 < bits.Length; i++ )
			{
				float x = BitConverter.ToInt16( raw, i * 6 ) / 32767f, y = BitConverter.ToInt16( raw, i * 6 + 2 ) / 32767f, z = BitConverter.ToInt16( raw, i * 6 + 4 ) / 32767f;
				float w = MathF.Sqrt( MathF.Max( 0, 1 - x * x - y * y - z * z ) );
				track.Rotations.Add( new( x, y, z, (bits[i / 8] >> (i % 8) & 1) != 0 ? -w : w ) );
			}
		}
	}

	static string Name( BinaryReader r, int size )
	{
		var bytes = r.ReadBytes( size );
		int end = Array.IndexOf( bytes, (byte)0 );
		return System.Text.Encoding.Latin1.GetString( bytes, 0, end < 0 ? bytes.Length : end );
	}

	static V3 Vec3( BinaryReader r ) => new( r.ReadSingle(), r.ReadSingle(), r.ReadSingle() );

	static M4 Matrix( BinaryReader r )
	{
		var m = new M4();
		for ( int i = 0; i < 16; i++ ) m.M[i] = r.ReadSingle();
		return m;
	}
}
