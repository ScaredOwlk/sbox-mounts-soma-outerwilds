// Readers for the Overlord / Overlord II container format.
// Format knowledge and parsing rules ported from TowerHeart (MIT, (c) 2026 TowerHeart contributors).
// Engine free on purpose: the probe tool compiles these same files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OverlordMount.Formats;

public sealed class Source : IDisposable
{
	const int PageSize = 1 << 16, MaxPages = 24;
	readonly Stream stream;
	readonly Dictionary<long, byte[]> pages = new();
	public long Length { get; }

	public Source( Stream stream ) { this.stream = stream; Length = stream.Length; }
	public Source( byte[] bytes ) : this( new MemoryStream( bytes, false ) ) { }
	public void Dispose() => stream.Dispose();

	byte[] Page( long index )
	{
		if ( pages.TryGetValue( index, out var page ) ) return page;
		if ( pages.Count >= MaxPages ) pages.Clear();
		long start = index * PageSize;
		page = new byte[(int)Math.Min( PageSize, Length - start )];
		stream.Position = start;
		stream.ReadExactly( page );
		return pages[index] = page;
	}

	public byte[] Read( long offset, long count )
	{
		if ( offset < 0 || count < 0 || offset + count > Length ) throw new InvalidDataException( "Read outside of the file" );
		var result = new byte[count];
		if ( count > PageSize )
		{
			stream.Position = offset;
			stream.ReadExactly( result );
			return result;
		}
		int done = 0;
		while ( done < count )
		{
			long at = offset + done;
			var page = Page( at / PageSize );
			int within = (int)(at % PageSize);
			int take = (int)Math.Min( count - done, page.Length - within );
			Array.Copy( page, within, result, done, take );
			done += take;
		}
		return result;
	}

	public byte U8( long at ) => Read( at, 1 )[0];
	public int I32( long at ) => BitConverter.ToInt32( Read( at, 4 ), 0 );
}

/// <summary>One field of a list: its id and absolute byte range.</summary>
public readonly record struct Entry( uint Id, long Start, long End )
{
	public long Size => End - Start;
}

public sealed class ListNode
{
	public readonly List<Entry> Entries = new();

	public Entry? Find( uint id )
	{
		foreach ( var e in Entries )
			if ( e.Id == id ) return e;
		return null;
	}

	public IEnumerable<Entry> All( uint id )
	{
		foreach ( var e in Entries )
			if ( e.Id == id ) yield return e;
	}

	/// <summary>
	/// A type byte t: below 128 it counts (u8 id, u8 offset) pairs; otherwise an i32 count follows, then
	/// t-128 byte pairs and count (i32, i32) pairs. Offsets are relative to the end of the header.
	/// </summary>
	public static ListNode Parse( Source s, long start, long end )
	{
		if ( start >= end || start < 0 || end > s.Length ) return null;
		long at = start;
		int type = s.U8( at++ ), small = type, big = 0;
		if ( type >= 128 )
		{
			if ( at + 4 > end ) return null;
			big = s.I32( at );
			at += 4;
			small = type - 128;
		}
		if ( big < 0 || big > 2_000_000 || at + small * 2L + big * 8L > end ) return null;
		var header = s.Read( at, small * 2L + big * 8L );
		long data = at + header.Length;
		var raw = new (uint Id, long Offset, int Order)[small + big];
		long previous = -1;
		for ( int i = 0; i < raw.Length; i++ )
		{
			if ( i == small ) previous = -1;
			uint id;
			long offset;
			if ( i < small )
			{
				id = header[i * 2];
				offset = header[i * 2 + 1];
			}
			else
			{
				int p = small * 2 + (i - small) * 8;
				int signed = BitConverter.ToInt32( header, p );
				offset = BitConverter.ToInt32( header, p + 4 );
				if ( signed < 0 ) return null;
				id = (uint)signed;
			}
			if ( offset < 0 || offset < previous || data + offset > end ) return null;
			previous = offset;
			raw[i] = (id, offset, i);
		}
		Array.Sort( raw, ( a, b ) => a.Offset != b.Offset ? a.Offset.CompareTo( b.Offset ) : a.Order.CompareTo( b.Order ) );
		var list = new ListNode();
		for ( int i = 0; i < raw.Length; i++ )
			list.Entries.Add( new Entry( raw[i].Id, data + raw[i].Offset, i + 1 < raw.Length ? data + raw[i + 1].Offset : end ) );
		return list;
	}
}

/// <summary>Helpers over one source.</summary>
public static class Read
{
	public static ListNode List( this Source s, Entry e ) => ListNode.Parse( s, e.Start, e.End );
	public static ListNode List( this Source s, Entry? e ) => e is { } v ? s.List( v ) : null;
	public static int Int( this Source s, Entry e ) => e.Size >= 4 ? s.I32( e.Start ) : 0;
	public static float Float( this Source s, Entry e ) => e.Size >= 4 ? BitConverter.ToSingle( s.Read( e.Start, 4 ), 0 ) : 0;
	public static byte[] Bytes( this Source s, Entry e ) => s.Read( e.Start, e.Size );

	public static string Str( this Source s, Entry? e )
	{
		if ( e is not { Size: >= 4 } v ) return "";
		int length = s.I32( v.Start );
		if ( length < 0 || length > v.Size - 4 ) return "";
		return Encoding.Latin1.GetString( s.Read( v.Start + 4, length ) ).TrimEnd( '\0' );
	}

	/// <summary>Four class bytes followed by a list.</summary>
	public static (uint Flag, ListNode List) Record( this Source s, Entry e )
	{
		if ( e.Size < 5 ) return default;
		uint flag = BitConverter.ToUInt32( s.Read( e.Start, 4 ), 0 );
		return (flag, ListNode.Parse( s, e.Start + 4, e.End ));
	}

	/// <summary>Records inside "list of lists of records".</summary>
	public static IEnumerable<(uint Flag, ListNode List, Entry Entry)> Wrapped( this Source s, Entry e )
	{
		if ( s.List( e ) is not { } outer ) yield break;
		foreach ( var wrapper in outer.Entries )
		{
			if ( s.List( wrapper ) is not { } records ) continue;
			foreach ( var item in records.Entries )
			{
				var (flag, list) = s.Record( item );
				if ( list is not null ) yield return (flag, list, item);
			}
		}
	}
}
