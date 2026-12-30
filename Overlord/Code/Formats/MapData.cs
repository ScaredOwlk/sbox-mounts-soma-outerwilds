using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OverlordMount.Formats;

/// <summary>A placeable object template: its global id and the model it is drawn with.</summary>
public sealed record Template( uint Id, string Name, string Model, byte Class, byte Family, Asset Asset, float ScaleMin = 1, float ScaleMax = 1 )
{
	/// <summary>The models of states 0 to 7, "" drawing nothing; null when the template has one look.</summary>
	public string[] States { get; init; }
}

/// <summary><see cref="Seed"/> picks the scale within the template's range; -1 when the entity has none.</summary>
public sealed record Placed( uint Template, string Script, string Layer, V3 Position, Q Rotation, int Seed = -1, PointLamp Light = null )
{
	public float Scale( Template template )
	{
		float min = template.ScaleMin, max = template.ScaleMax;
		if ( !(max > min) ) return 1;
		return Seed < 0 ? Math.Clamp( 1, min, max ) : min + (max - min) * Seed / 255f;
	}
}

/// <summary>A point light carried by an entity. Offset and radius are in game units.</summary>
public sealed record PointLamp( V3 Offset, float Radius, V3 Colour );

/// <summary>A map's lighting preset. Colours are the stored bytes (gamma), directions are the way the light travels.</summary>
public sealed record EnvironmentPreset( string Name, V3 Ambient, V3 Light0, V3 Light0Dir, V3 Light1, V3 Light1Dir,
	V3 Fog, float FogStart, float FogEnd );

public sealed class MapData
{
	public int Width, Height;
	public float[] Heights = Array.Empty<float>();
	public readonly List<Placed> Entities = new();
	/// <summary>Global id of the lighting preset the map opens with, zero if it names none.</summary>
	public uint Environment;
	/// <summary>Four bytes per terrain sample, and the global id of the ground texture set.</summary>
	public byte[] Cells = Array.Empty<byte>();
	public uint TextureSet;

	/// <summary>Editor stand-ins (arrows, spawn and marker signs, blocker boxes), never drawn by the game.</summary>
	public List<MapState> States = new();
	public List<MapScript> Scripts = new();
	public string StartState = "";

	const string Nothing = "[OVERLORDTOWER_STATIC_OPTIMIZED]OBJ\\0";

	static bool IsNothing( string model ) => model.Equals( Nothing, StringComparison.OrdinalIgnoreCase );

	public static bool IsEditorModel( string chunk ) => chunk is not null
		&& (chunk.StartsWith( "[MAPEDITOR]", StringComparison.OrdinalIgnoreCase ) || chunk.StartsWith( "[WNBLOCKERS]", StringComparison.OrdinalIgnoreCase ));

	/// <summary>Invisible floors and other stand-ins: solid in the game, never seen.</summary>
	public static bool IsUnseen( string chunk, string template ) =>
		Library.Namespace( chunk ?? "" ).Contains( "INVISIBLE", StringComparison.OrdinalIgnoreCase )
		|| (template ?? "").Contains( "Invisible", StringComparison.OrdinalIgnoreCase );

	public static EnvironmentPreset FindEnvironment( Library library, uint id )
	{
		if ( id == 0 ) return null;
		foreach ( var pack in library.Packs )
		{
			if ( pack.Objects.Count == 0 ) continue;
			using var s = pack.Open();
			foreach ( var asset in pack.Objects )
			{
				if ( asset.Flag != 0x04000083 ) continue;
				var (_, f) = s.Record( new Entry( 0, asset.Start, asset.End ) );
				if ( f?.Find( 22 ) is not { Size: >= 4 } gid || (uint)s.Int( gid ) != id ) continue;

				V3 Colour( uint field )
				{
					if ( f.Find( field ) is not { Size: >= 3 } e ) return default;
					var b = s.Read( e.Start, 3 );
					return new( b[0] / 255f, b[1] / 255f, b[2] / 255f );
				}
				float Float( uint field ) => f.Find( field ) is { Size: >= 4 } e ? BitConverter.ToSingle( s.Read( e.Start, 4 ), 0 ) : 0;
				V3 Vector( uint field ) => new( Float( field ), Float( field + 1 ), Float( field + 2 ) );

				return new( asset.Name, Colour( 3025 ), Colour( 3026 ), Vector( 3027 ), Colour( 3030 ), Vector( 3031 ),
					Colour( 3022 ), Float( 3023 ), Float( 3024 ) );
			}
		}
		return null;
	}

	static PointLamp Lamp( Source s, ListNode light )
	{
		V3 offset = default;
		if ( light.Find( 3025 ) is { Size: >= 12 } o )
		{
			var b = s.Read( o.Start, 12 );
			offset = new( BitConverter.ToSingle( b, 0 ), BitConverter.ToSingle( b, 4 ), BitConverter.ToSingle( b, 8 ) );
		}
		float radius = light.Find( 3027 ) is { Size: >= 4 } r ? BitConverter.ToSingle( s.Read( r.Start, 4 ), 0 ) : 0;
		V3 colour = default;
		if ( light.Find( 3024 ) is { Size: >= 3 } c )
		{
			var b = s.Read( c.Start, 3 );
			colour = new( b[0] / 255f, b[1] / 255f, b[2] / 255f );
		}
		return radius > 0 && radius < 1000 && (colour.X > 0 || colour.Y > 0 || colour.Z > 0) ? new( offset, radius, colour ) : null;
	}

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
					// Structures and props can draw per state (field 70, entry 40 + n, its field 42): a map opens in state 0.
					if ( family is 80 or 48 && s.List( f.Find( 70 ) ) is { } states && s.List( states.Find( 40 ) ) is { } opening
						&& s.List( opening.Find( 42 ) ) is { } link && s.Str( link.Find( 20 ) ) is var own && own.StartsWith( '[' ) )
						model = Library.Qualify( own, asset.Chunk );
					// This one stands for "nothing to see".
					if ( IsNothing( model ) ) model = "";
					string[] looks = null;
					if ( family is 80 or 48 && s.List( f.Find( 70 ) ) is { } all )
					{
						looks = new string[8];
						for ( uint n = 0; n < 8; n++ )
						{
							var chunk = s.Str( s.List( s.List( all.Find( 40 + n ) )?.Find( 42 ) )?.Find( 20 ) );
							looks[n] = chunk.StartsWith( '[' ) && !IsNothing( Library.Qualify( chunk, asset.Chunk ) ) ? Library.Qualify( chunk, asset.Chunk ) : "";
						}
						// All the same means there is nothing to choose.
						if ( looks.All( l => l == looks[0] ) ) looks = null;
					}
					// Only objects and destructible props keep a scale range in fields 36 and 37.
					float min = 1, max = 1;
					if ( family is 70 or 48 && f.Find( 36 ) is { Size: >= 4 } a && f.Find( 37 ) is { Size: >= 4 } b )
					{
						float lo = BitConverter.ToSingle( s.Read( a.Start, 4 ), 0 ), hi = BitConverter.ToSingle( s.Read( b.Start, 4 ), 0 );
						if ( lo > 0 && hi >= lo && hi < 100 ) (min, max) = (lo, hi);
					}
					result.TryAdd( (uint)s.Int( id ), new( (uint)s.Int( id ), asset.Name, model, asset.Class0, family, asset, min, max ) { States = looks } );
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
				map.Cells = raw;
				for ( int i = 0; i < cells; i++ ) map.Heights[i] = (raw[i * 4] | (raw[i * 4 + 1] & 15) << 8) / 32f;
			}
		}

		// Item 28 is the preset the map runs with, item 27 the one picked in the editor.
		uint Reference( uint item ) => s.List( main.Find( item ) )?.Find( 19 ) is { Size: >= 4 } e ? (uint)s.Int( e ) : 0;
		map.TextureSet = Reference( 26 );
		try
		{
			map.States = MapStates.States( s, main );
			map.StartState = MapStates.Start( s, main );
			map.Scripts = MapStates.Scripts( s, main );
		}
		catch ( Exception ) { } // the map still loads with nothing to choose
		map.Environment = Reference( 28 ) is var active && active != 0 ? active : Reference( 27 );

		if ( s.List( main.Find( 21 ) ) is not { } layers ) return map;
		foreach ( var item in layers.All( 20 ) )
			foreach ( var (_, group, _) in s.Wrapped( item ) )
			{
				var layer = s.Str( group.Find( 31 ) );
				if ( group.Find( 32 ) is not { } members ) continue;
				foreach ( var (flag, e, _) in s.Wrapped( members ) )
				{
					if ( e.Find( 20 ) is not { Size: >= 12 } position ) continue;
					uint template = e.Find( 11 ) is { Size: >= 4 } t ? (uint)s.Int( t ) : uint.MaxValue;
					var light = e.Find( 3080 ) is { } block && s.List( block ) is { } lamp ? Lamp( s, lamp ) : null;
					if ( template == uint.MaxValue && light is null ) continue;
					int seed = e.Find( 41 ) is { Size: >= 1 } rolled ? s.U8( rolled.Start ) : -1;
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
					map.Entities.Add( new( template, s.Str( e.Find( 12 ) ), layer,
						new( BitConverter.ToSingle( p, 0 ), BitConverter.ToSingle( p, 4 ), BitConverter.ToSingle( p, 8 ) ), rotation, seed, light ) );
				}
			}
		return map;
	}
}
