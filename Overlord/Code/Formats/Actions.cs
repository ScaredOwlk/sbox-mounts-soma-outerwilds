// Sound actions, particle effects and the links templates make to them.
// Layout from TowerHeart (MIT), formats/effect and guide/effects-actions.md. Field meanings marked there as guesses stay guesses here.
using System;
using System.Collections.Generic;
using System.IO;

namespace OverlordMount.Formats;

public sealed record SoundStep( string Chunk, string Name, float Volume, float MinDistance, float MaxDistance, float Start, int Target, int Count );

/// <summary>A named noise: several sound records the game picks between.</summary>
public sealed record SoundAction( uint Id, string Name, Asset Asset, List<SoundStep> Events );

public sealed class ParticleType
{
	public int Id, Cell = -1;
	public string Name = "";
	public V3 Position, PositionSpread, Velocity, VelocitySpread, Acceleration;
	public float Life = 1, LifeSpread, SizeMin = 0.2f, SizeMax = 0.2f;
	public V3 ColourMin = new( 1, 1, 1 ), ColourMax = new( 1, 1, 1 );
	public readonly List<SoundStep> Events = new();
}

public sealed record ParticleSystemData( uint Id, string Name, Asset Asset, List<ParticleType> Types );

/// <summary>An effect or a sound action a template names, on a bone and offset.</summary>
public sealed record Link( bool Sound, uint Id, string Name, string Bone, V3 Offset );

public static class Actions
{
	public const uint ActionFlag = 0x040000B0, EffectFlag = 0x00730034;

	static float Float( Source s, ListNode f, uint id, float fallback = 0 )
	{
		if ( f.Find( id ) is not { Size: 4 } e ) return fallback;
		var value = s.Float( e );
		return float.IsFinite( value ) && MathF.Abs( value ) < 1e7f ? value : fallback;
	}

	static V3 Vector( Source s, ListNode f, uint id )
	{
		if ( f.Find( id ) is not { Size: 12 } e ) return default;
		var b = s.Bytes( e );
		var v = new V3( BitConverter.ToSingle( b, 0 ), BitConverter.ToSingle( b, 4 ), BitConverter.ToSingle( b, 8 ) );
		return float.IsFinite( v.X + v.Y + v.Z ) ? v : default;
	}

	/// <summary>The records of a wrapped list {10 next id, 1 -> records}.</summary>
	static IEnumerable<ListNode> Records( Source s, ListNode owner, uint field )
	{
		if ( s.List( owner?.Find( field ) )?.Find( 1 ) is not { Size: > 1 } inner || s.List( inner ) is not { } records ) yield break;
		foreach ( var e in records.Entries )
			if ( s.Record( e ).List is { } list ) yield return list;
	}

	static SoundStep Step( Source s, ListNode e )
	{
		var link = e.Find( 70 ) is { Size: > 1 } l ? s.List( l ) : null;
		return new( s.Str( link?.Find( 20 ) ), s.Str( link?.Find( 21 ) ), Math.Clamp( Float( s, e, 63, 1 ), 0, 1 ),
			Float( s, e, 65 ), Float( s, e, 66 ), Float( s, e, 23 ), e.Find( 50 ) is { Size: 4 } t ? s.Int( t ) : -1,
			e.Find( 54 ) is { Size: 4 } n ? Math.Clamp( s.Int( n ), 0, 200 ) : 0 );
	}

	public static SoundAction Action( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var events = new List<SoundStep>();
		foreach ( var e in Records( s, f, 40 ) ) events.Add( Step( s, e ) );
		return new( f.Find( 22 ) is { Size: 4 } id ? (uint)s.Int( id ) : 0, asset.Name, asset, events );
	}

	public static ParticleSystemData Effect( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var types = new List<ParticleType>();
		var payload = s.List( f.Find( 1 ) );
		foreach ( var t in Records( s, payload, 30 ) )
		{
			V3 Colour( uint field )
			{
				if ( t.Find( field ) is not { Size: 4 } e ) return new( 1, 1, 1 );
				var b = s.Bytes( e );
				return new( b[0] / 255f, b[1] / 255f, b[2] / 255f );
			}
			var type = new ParticleType
			{
				Id = t.Find( 1 ) is { Size: 4 } id ? s.Int( id ) : -1,
				Name = s.Str( t.Find( 2 ) ),
				Cell = t.Find( 52 ) is { Size: 4 } cell ? s.Int( cell ) : -1,
				Position = Vector( s, t, 21 ), PositionSpread = Vector( s, t, 24 ),
				Velocity = Vector( s, t, 25 ), VelocitySpread = Vector( s, t, 26 ),
				Acceleration = Vector( s, t, 27 ),
				Life = Math.Clamp( Float( s, t, 23, 1 ), 0.05f, 30 ), LifeSpread = Math.Clamp( Float( s, t, 34 ), 0, 30 ),
				SizeMin = Math.Clamp( Float( s, t, 29, 0.2f ), 0, 20 ), SizeMax = Math.Clamp( Float( s, t, 30, 0.2f ), 0, 20 ),
				ColourMin = Colour( 58 ), ColourMax = Colour( 69 )
			};
			foreach ( var e in Records( s, t, 50 ) ) type.Events.Add( Step( s, e ) );
			types.Add( type );
		}
		return new( f.Find( 22 ) is { Size: 4 } gid ? (uint)s.Int( gid ) : 0, asset.Name, asset, types );
	}

	/// <summary>Every effect and sound action link in a template record.</summary>
	public static List<Link> Links( Asset template )
	{
		var result = new List<Link>();
		var (s, f) = Pack.Load( template );
		foreach ( var entry in f.Entries )
		{
			if ( entry.Size < 8 ) continue;
			if ( s.List( entry ) is not { Entries.Count: 1 } outer || outer.Entries[0] is not { Id: 1, Size: > 1 } inner ) continue;
			if ( s.List( inner ) is not { } records ) continue;
			foreach ( var item in records.Entries )
			{
				var (flag, record) = s.Record( item );
				if ( record is null || (flag & 0xFFFFFF00) != 0x00460700 ) break;
				int kind = (byte)flag;
				if ( kind is not (86 or 88) ) continue;
				var target = s.List( record.Find( 40 ) );
				var reference = s.List( target?.Find( 20 ) );
				if ( reference?.Find( 19 ) is not { Size: 4 } id ) continue;
				result.Add( new( kind == 88, (uint)s.Int( id ), s.Str( reference.Find( 20 ) ), s.Str( record.Find( 22 ) ),
					target is null ? default : Vector( s, target, 21 ) ) );
			}
		}
		return result;
	}

	/// <summary>The cells of the particle sheet (item 86 of the system pack): left, top, right, bottom in 0..1.</summary>
	public static List<(float Left, float Top, float Right, float Bottom)> ParticleCells( Library library )
	{
		var cells = new List<(float, float, float, float)>();
		foreach ( var pack in library.Packs )
		{
			if ( !System.IO.Path.GetFileName( pack.Path ).Equals( "System.psp", StringComparison.OrdinalIgnoreCase ) ) continue;
			using var s = pack.Open();
			if ( s.List( Pack.Top( s ).Find( 86 ) )?.Find( 11 ) is not { Size: > 5 } table ) continue;
			var b = s.Bytes( table );
			for ( int at = 5; at + 16 <= b.Length; at += 16 )
				cells.Add( (BitConverter.ToSingle( b, at ), BitConverter.ToSingle( b, at + 12 ), BitConverter.ToSingle( b, at + 8 ), BitConverter.ToSingle( b, at + 4 )) );
		}
		return cells;
	}
}
