// What changes about a map: its named states (layers on and off) and the states its scripts give pieces.
// Layout from TowerHeart (MIT), formats/map and formats/script and guide/maps.md. No script is run: calls are read off the byte code.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OverlordMount.Formats;

/// <summary>Layers a named state switches: 1 on, 0 off. Rows that leave a layer alone are not kept.</summary>
public sealed record MapState( string Name, List<(string Layer, int Value)> Rows );

/// <summary>The SetState calls of one script: fixed numbers by piece, and pieces whose number is a meta int of the save.</summary>
public sealed class MapScript
{
	public string Name = "";
	public readonly Dictionary<string, HashSet<int>> Pieces = new( StringComparer.OrdinalIgnoreCase );
	public readonly List<(string Meta, string Piece)> ByMeta = new();
}

public static class MapStates
{
	/// <summary>Item 35 of the map's main list.</summary>
	public static List<MapState> States( Source s, ListNode main )
	{
		var states = new List<MapState>();
		if ( main.Find( 35 ) is not { } item ) return states;
		foreach ( var (_, record, _) in s.Wrapped( item ) )
		{
			var body = s.List( record.Find( 21 ) );
			if ( body?.Find( 20 ) is not { Size: >= 4 } list ) continue;
			var names = new List<string>();
			var bytes = s.Bytes( list );
			int count = BitConverter.ToInt32( bytes, 0 );
			for ( int i = 0, at = 4; i < count && at + 4 <= bytes.Length; i++ )
			{
				int length = BitConverter.ToInt32( bytes, at );
				at += 4;
				if ( length < 0 || length > bytes.Length - at ) break;
				names.Add( Encoding.Latin1.GetString( bytes, at, length ).TrimEnd( '\0' ) );
				at += length;
			}
			var values = Numbers( s, body.Find( 22 ) );
			var rows = new List<(string, int)>();
			for ( int i = 0; i < names.Count && i < values.Count; i++ )
				if ( values[i] is 0 or 1 ) rows.Add( (names[i][(names[i].IndexOf( '@' ) + 1)..], values[i]) );
			states.Add( new( s.Str( record.Find( 20 ) ), rows ) );
		}
		return states;
	}

	static List<int> Numbers( Source s, Entry? entry )
	{
		var result = new List<int>();
		var list = s.List( entry );
		if ( list?.Find( 22 ) is not { Size: >= 4 } n || list.Find( 23 ) is not { } values ) return result;
		int count = s.Int( n );
		if ( count < 0 || count * 4L > values.Size ) return result;
		var bytes = s.Read( values.Start, count * 4 );
		for ( int i = 0; i < count; i++ ) result.Add( BitConverter.ToInt32( bytes, i * 4 ) );
		return result;
	}

	/// <summary>The name of the state the map opens in (item 31), or "".</summary>
	public static string Start( Source s, ListNode main )
	{
		if ( s.List( main.Find( 31 ) )?.Find( 32 ) is not { } item ) return "";
		var name = "";
		foreach ( var (_, record, _) in s.Wrapped( item ) )
		{
			var found = s.Str( record.Find( 31 ) );
			if ( name.Length == 0 || found == "DEFAULT" ) name = found;
		}
		return name;
	}

	/// <summary>Scripts of item 25 that set piece states.</summary>
	public static List<MapScript> Scripts( Source s, ListNode main )
	{
		var scripts = new List<MapScript>();
		if ( main.Find( 25 ) is not { } item ) return scripts;
		foreach ( var (_, record, _) in s.Wrapped( item ) )
		{
			var body = s.List( record.Find( 30 ) );
			if ( body?.Find( 23 ) is not { Size: > 22 } code ) continue;
			var script = new MapScript { Name = s.Str( body.Find( 20 ) ) };
			try { Lua.Scan( s.Bytes( code ), script ); }
			catch ( Exception ) { continue; }
			if ( script.Pieces.Count > 0 || script.ByMeta.Count > 0 ) scripts.Add( script );
		}
		return scripts;
	}
}

/// <summary>Just enough of Lua 5.0 byte code to read the arguments of SetState.</summary>
public static class Lua
{
	sealed record Global( string Name );
	sealed record Meta( string Name );

	public static void Scan( byte[] chunk, MapScript into )
	{
		if ( chunk.Length < 22 || chunk[0] != 0x1b || chunk[1] != 'L' || chunk[4] != 0x50 || chunk[5] != 1
			|| chunk[6] != 4 || chunk[7] != 4 || chunk[8] != 4 || chunk[13] != 8 ) throw new InvalidDataException( "Not the byte code of the game" );
		var reader = new BinaryReader( new MemoryStream( chunk ) );
		reader.BaseStream.Position = 22;
		Function( reader, into, 0 );
	}

	static int Count( BinaryReader r, int each )
	{
		int n = r.ReadInt32();
		if ( n < 0 || n > (r.BaseStream.Length - r.BaseStream.Position) / each ) throw new InvalidDataException( "Broken chunk" );
		return n;
	}

	static string Text( BinaryReader r )
	{
		int size = Count( r, 1 );
		var bytes = r.ReadBytes( size );
		return Encoding.Latin1.GetString( bytes, 0, size > 0 && bytes[size - 1] == 0 ? size - 1 : size );
	}

	static void Function( BinaryReader r, MapScript into, int depth )
	{
		if ( depth > 32 ) throw new InvalidDataException( "Functions nested too deep" );
		Text( r );
		r.ReadInt32();
		r.ReadBytes( 4 );
		r.ReadBytes( Count( r, 4 ) * 4 );
		for ( int i = Count( r, 9 ); i > 0; i-- )
		{
			Text( r );
			r.ReadInt64();
		}
		for ( int i = Count( r, 4 ); i > 0; i-- ) Text( r );
		var constants = new object[Count( r, 1 )];
		for ( int i = 0; i < constants.Length; i++ )
			constants[i] = r.ReadByte() switch { 0 => null, 1 => r.ReadByte() != 0, 3 => r.ReadDouble(), 4 => Text( r ), _ => throw new InvalidDataException( "Unknown constant" ) };
		for ( int i = Count( r, 1 ); i > 0; i-- ) Function( r, into, depth + 1 );
		var code = new uint[Count( r, 4 )];
		for ( int i = 0; i < code.Length; i++ ) code[i] = r.ReadUInt32();

		var register = new object[512];
		var globals = new Dictionary<string, object>();
		foreach ( var word in code )
		{
			int op = (int)(word & 63), a = (int)(word >> 24), b = (int)(word >> 15) & 511, c = (int)(word >> 6) & 511, bx = (int)(word >> 6) & 0x3FFFF;
			switch ( op )
			{
				case 0: register[a] = register[b]; break; // MOVE
				case 1: register[a] = bx < constants.Length ? constants[bx] : null; break; // LOADK
				case 5: // GETGLOBAL
					var name = bx < constants.Length ? constants[bx] as string : null;
					register[a] = name is null ? null : globals.TryGetValue( name, out var known ) ? known : new Global( name );
					break;
				case 7: // SETGLOBAL
					if ( bx < constants.Length && constants[bx] is string set ) globals[set] = register[a];
					break;
				case 25: // CALL
					var called = register[a] as Global;
					// B 0 takes everything up to the top, as when the last argument is itself a call.
					object first = b is 0 or >= 2 ? register[a + 1] : null, second = b is 0 or >= 3 ? register[a + 2] : null;
					for ( int i = a; i < register.Length && i < a + 8; i++ ) register[i] = null;
					if ( called?.Name == "GetMetaInt" && first is string meta && c != 1 ) register[a] = new Meta( meta );
					else if ( called?.Name == "SetState" && first is string piece )
					{
						if ( second is Meta from ) { if ( !into.ByMeta.Contains( (from.Name, piece) ) ) into.ByMeta.Add( (from.Name, piece) ); }
						else if ( second is double number && number >= 0 && number < 8 )
						{
							if ( !into.Pieces.TryGetValue( piece, out var values ) ) into.Pieces[piece] = values = new();
							values.Add( (int)number );
						}
					}
					break;
				case 2: case 3: case 4: case 6: case 10: case 11: case 12: case 13: case 14: case 15: case 16: case 17: case 18: case 19: case 34:
					register[a] = null;
					break;
			}
		}
	}
}
