using System;
using System.Collections.Generic;
using System.IO;

namespace OverlordMount.Formats;

/// <summary>A placeable object template: its global id and the model it is drawn with.</summary>
public sealed record Template( uint Id, string Name, string Model, byte Class, byte Family, Asset Asset );

public sealed record Placed( uint Template, string Script, string Layer, V3 Position, Q Rotation );

public sealed class MapData
{
	public int Width, Height;
	public float[] Heights = Array.Empty<float>();
	public readonly List<Placed> Entities = new();

	public static Dictionary<uint, Template> Templates( Library library, List<string> errors = null )
	{
		var result = new Dictionary<uint, Template>();
		foreach ( var pack in library.Packs )
		{
			if ( pack.Objects.Count == 0 ) continue;
			using var s = pack.Open();
			foreach ( var asset in pack.Objects )
			{
				if ( asset.Class2 != 70 ) continue;
				try
				{
					var (_, f) = s.Record( new Entry( 0, asset.Start, asset.End ) );
					if ( f?.Find( 22 ) is not { Size: >= 4 } id ) continue;
					byte family = asset.Class1;
					// item 30, spawner 67, structure 50, props 31 then 30, objects 31
					uint[] fields = family switch { 32 => [30], 64 => [67], 80 => [50], 33 or 48 => [31, 30], 70 => [31], _ => [] };
					string model = "";
					foreach ( var field in fields )
					{
						var chunk = s.Str( s.List( f.Find( field ) )?.Find( 20 ) );
						if ( !chunk.StartsWith( '[' ) ) continue;
						model = Library.Qualify( chunk, asset.Chunk );
						break;
					}
					result.TryAdd( (uint)s.Int( id ), new( (uint)s.Int( id ), asset.Name, model, asset.Class0, family, asset ) );
				}
				catch ( Exception e ) { errors?.Add( $"{pack.Path} {asset.Name}: {e.Message}" ); }
			}
		}
		return result;
	}

	public static MapData Load( Source s )
	{
		if ( s.Length < 64 || s.Read( 0, 3 ) is not [(byte)'O', (byte)'M', (byte)'P'] ) throw new InvalidDataException( "Not a map" );
		long end = s.Length;
		var tail = s.Read( end - 16, 8 );
		if ( BitConverter.ToUInt32( tail, 0 ) == 0xDEADBEEF ) end -= 16;
		// The main list follows the header list; find the big list that starts with items 20 and 21.
		ListNode main = null;
		for ( long at = 0x2C; at < Math.Min( end, 0x2B + 65536 ) && main is null; at++ )
		{
			if ( s.U8( at ) < 128 ) continue;
			var candidate = ListNode.Parse( s, at, end );
			if ( candidate is { Entries.Count: >= 4 } && candidate.Entries[0].Id == 20 && candidate.Entries[1].Id == 21 ) main = candidate;
		}
		if ( main is null ) throw new InvalidDataException( "Map main list not found" );

		var map = new MapData();
		if ( s.List( main.Find( 20 ) ) is { } terrain && terrain.Find( 30 ) is { } w && terrain.Find( 31 ) is { } h && terrain.Find( 33 ) is { } grid )
		{
			map.Width = s.Int( w );
			map.Height = s.Int( h );
			long cells = (long)map.Width * map.Height;
			if ( cells > 0 && cells <= 1 << 22 && grid.Size >= cells * 4 )
			{
				var raw = s.Read( grid.Start, cells * 4 );
				map.Heights = new float[cells];
				for ( int i = 0; i < cells; i++ ) map.Heights[i] = (raw[i * 4] | (raw[i * 4 + 1] & 15) << 8) / 32f;
			}
		}

		if ( s.List( main.Find( 21 ) ) is not { } layers ) return map;
		foreach ( var item in layers.All( 20 ) )
			foreach ( var (_, group, _) in s.Wrapped( item ) )
			{
				var layer = s.Str( group.Find( 31 ) );
				if ( group.Find( 32 ) is not { } members ) continue;
				foreach ( var (flag, e, _) in s.Wrapped( members ) )
				{
					if ( e.Find( 20 ) is not { Size: >= 12 } position || e.Find( 11 ) is not { Size: >= 4 } template ) continue;
					var p = s.Read( position.Start, 12 );
					var rotation = Q.Identity;
					if ( e.Find( 21 ) is { Size: >= 16 } r )
					{
						var q = s.Read( r.Start, 16 );
						rotation = new( BitConverter.ToSingle( q, 0 ), BitConverter.ToSingle( q, 4 ), BitConverter.ToSingle( q, 8 ), BitConverter.ToSingle( q, 12 ) );
					}
					else if ( (byte)(flag >> 8) == 80 && e.Find( 61 ) is { Size: 4 } turns )
					{
						float half = s.Int( turns ) * MathF.PI / 4;
						rotation = new( 0, MathF.Sin( half ), 0, MathF.Cos( half ) );
					}
					map.Entities.Add( new( (uint)s.Int( template ), s.Str( e.Find( 12 ) ), layer,
						new( BitConverter.ToSingle( p, 0 ), BitConverter.ToSingle( p, 4 ), BitConverter.ToSingle( p, 8 ) ), rotation ) );
				}
			}
		return map;
	}
}
