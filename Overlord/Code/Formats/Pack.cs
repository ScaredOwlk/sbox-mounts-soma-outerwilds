using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OverlordMount.Formats;

public enum AssetKind { Other, Model, Mesh, Animation, Material, Texture, CubeMap, Sound }

public sealed record Asset( Pack Pack, string Chunk, string Name, uint Flag, long Start, long End )
{
	public byte Class0 => (byte)Flag;
	public byte Class1 => (byte)(Flag >> 8);
	public byte Class2 => (byte)(Flag >> 16);

	public AssetKind Kind => Class0 == 0 && Class1 == 0 && Class2 == 161 ? AssetKind.Sound
		: Class1 == 6 && Class2 == 65 ? AssetKind.Material
		: (Class1 != 0 || Class2 != 65) ? AssetKind.Other
		: Class0 switch { 75 => AssetKind.Model, 53 => AssetKind.Mesh, 5 => AssetKind.Animation, 61 => AssetKind.Texture, 153 => AssetKind.CubeMap, _ => AssetKind.Other };
}

public sealed class Pack
{
	public string Path { get; }
	public string Title { get; private set; } = "";
	public uint Id { get; private set; }
	public ushort Version { get; private set; }
	public readonly List<Asset> Assets = new();
	/// <summary>Records of the namespace items: object templates among them (third class byte 70).</summary>
	public readonly List<Asset> Objects = new();
	readonly Func<string, Stream> open;

	Pack( string path, Func<string, Stream> open ) { Path = path; this.open = open; }

	public Source Open() => new( open( Path ) );

	/// <summary>The top level list: text tables, the particle map and the game's own settings live here.</summary>
	public static ListNode Top( Source s )
	{
		long end = s.Length;
		var tail = s.Read( end - 16, 8 );
		if ( BitConverter.ToUInt32( tail, 0 ) == 0xDEADBEEF && BitConverter.ToUInt32( tail, 4 ) == 0xFEEDDEAF ) end -= 16;
		return ListNode.Parse( s, 176, end ) ?? throw new InvalidDataException( "Malformed top list" );
	}

	/// <summary>A record as a source of its own, so loaders never hold a whole pack in memory.</summary>
	public static (Source Source, ListNode List) Load( Asset asset )
	{
		using var file = asset.Pack.Open();
		var source = new Source( file.Read( asset.Start, asset.End - asset.Start ) );
		var (_, list) = source.Record( new Entry( 0, 0, source.Length ) );
		return (source, list ?? throw new InvalidDataException( $"{asset.Chunk} is not a record" ));
	}

	public static Pack Index( string path, Func<string, Stream> open )
	{
		var pack = new Pack( path, open );
		using var s = pack.Open();
		if ( s.Length < 193 || Encoding.ASCII.GetString( s.Read( 0, 3 ) ) != "RPK" )
			throw new InvalidDataException( "Not a resource pack" );
		pack.Version = BitConverter.ToUInt16( s.Read( 4, 2 ), 0 );
		pack.Id = (uint)s.I32( 8 );
		var title = Encoding.Latin1.GetString( s.Read( 16, 160 ) );
		pack.Title = title.Split( '\0' )[0];

		var top = Top( s );

		foreach ( var item in top.Entries )
		{
			var outer = s.List( item );
			if ( outer is null ) continue;
			bool main = item.Id == 26;
			if ( !main )
			{
				// namespace: { 20 number, 21 -> list of lists of records }
				if ( outer.Find( 20 ) is null || outer.Find( 21 ) is not { } records ) continue;
				outer = s.List( records );
				if ( outer is null ) continue;
			}
			foreach ( var wrapper in outer.Entries )
			{
				if ( s.List( wrapper ) is not { } list ) continue;
				foreach ( var e in list.Entries )
				{
					var (flag, record) = s.Record( e );
					if ( record is null ) continue;
					var asset = new Asset( pack, s.Str( record.Find( 20 ) ), s.Str( record.Find( 21 ) ), flag, e.Start, e.End );
					(main ? pack.Assets : pack.Objects).Add( asset );
				}
			}
		}
		return pack;
	}
}

/// <summary>Every indexed pack of one installation.</summary>
public sealed class Library
{
	public readonly List<Pack> Packs = new();
	public readonly List<string> Errors = new();
	readonly Dictionary<string, List<Asset>> chunks = new( StringComparer.OrdinalIgnoreCase );

	Dictionary<string, List<Asset>> animations;

	/// <summary>Every animation of a namespace, whatever pack it is in.</summary>
	public IReadOnlyList<Asset> Animations( string space )
	{
		lock ( chunks )
		{
			if ( animations is null )
			{
				animations = new( StringComparer.OrdinalIgnoreCase );
				foreach ( var pack in Packs )
					foreach ( var a in pack.Assets )
					{
						if ( a.Kind != AssetKind.Animation ) continue;
						var key = Namespace( a.Chunk );
						if ( !animations.TryGetValue( key, out var list ) ) animations[key] = list = new();
						list.Add( a );
					}
			}
			return animations.TryGetValue( space, out var found ) ? found : Array.Empty<Asset>();
		}
	}

	/// <summary>"MINION" out of "[MINION]OBJ\50".</summary>
	public static string Namespace( string chunk )
	{
		int close = chunk.IndexOf( ']' );
		return chunk.StartsWith( '[' ) && close > 0 ? chunk[1..close] : "";
	}

	public void Add( string path, Func<string, Stream> open )
	{
		try
		{
			var pack = Pack.Index( path, open );
			Packs.Add( pack );
			foreach ( var a in pack.Assets )
			{
				if ( a.Chunk.Length == 0 ) continue;
				if ( !chunks.TryGetValue( a.Chunk, out var list ) ) chunks[a.Chunk] = list = new();
				list.Add( a );
			}
		}
		catch ( Exception e ) { Errors.Add( $"{path}: {e.Message}" ); }
	}

	/// <summary>"[]MESH\1" borrows the namespace of the record that names it.</summary>
	public static string Qualify( string chunk, string owner )
	{
		if ( !chunk.StartsWith( "[]", StringComparison.Ordinal ) ) return chunk;
		int close = owner.IndexOf( ']' );
		return close < 0 ? chunk : owner[..(close + 1)] + chunk[2..];
	}

	/// <summary>The record of a chunk, the owner's own pack winning.</summary>
	public Asset Find( string chunk, Asset owner, AssetKind kind )
	{
		if ( string.IsNullOrEmpty( chunk ) ) return null;
		if ( owner is not null ) chunk = Qualify( chunk, owner.Chunk );
		if ( !chunks.TryGetValue( chunk, out var list ) ) return null;
		Asset any = null;
		foreach ( var a in list )
		{
			if ( a.Kind != kind ) continue;
			if ( a.Pack == owner?.Pack ) return a;
			any ??= a;
		}
		return any;
	}
}
