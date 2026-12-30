using System;
using System.Collections.Generic;

namespace OverlordMount.Formats;

/// <summary>
/// Travel stored inside a clip: the bone that carries the creature away from its origin, how far it
/// gets (game units, on the ground plane) and what to take off each frame so the body can do the moving.
/// </summary>
public sealed record Travel( int Bone, V3 Offset, V3 Delta, float Seconds )
{
	/// <summary>Less than this and the clip is played in place.</summary>
	const float Minimum = 0.2f;

	/// <returns>Null when the clip does not travel.</returns>
	public static Travel Find( BoneData[] bones, M4[] world, ClipData clip )
	{
		var tracks = new Dictionary<string, TrackData>( StringComparer.OrdinalIgnoreCase );
		foreach ( var t in clip.Tracks ) tracks.TryAdd( t.Bone, t );
		float seconds = clip.DurationUs / 1e6f;

		// Parents come first, so the first bone that travels is the one carrying the rest.
		var depth = new int[bones.Length];
		for ( int i = 0; i < bones.Length; i++ )
		{
			int parent = bones[i].Parent;
			depth[i] = parent < 0 ? 0 : depth[parent] + 1;
			if ( depth[i] > 2 || !tracks.TryGetValue( bones[i].Name, out var track ) || track.Positions.Count == 0 ) continue;
			var rest = parent < 0 ? M4.Identity : world[parent];
			var delta = Flat( rest.Point( track.Positions[^1].Value ) - rest.Point( track.Positions[0].Value ) );
			var offset = Flat( rest.Point( track.Positions[0].Value ) - rest.Point( bones[i].Local.Row( 3 ) ) );
			bool moves = delta.Length >= Minimum, displaced = offset.Length >= Minimum * 2;
			if ( !moves && !displaced ) continue;
			return new( i, displaced ? offset : default, moves ? delta : default, seconds );
		}
		return null;
	}

	/// <summary>The travelling bone's local position with the travel up to this time taken out.</summary>
	public V3 Strip( BoneData[] bones, M4[] world, V3 local, double seconds )
	{
		float t = Seconds > 0 ? (float)Math.Clamp( seconds / Seconds, 0, 1 ) : 0;
		var away = Offset + Delta * t;
		int parent = bones[Bone].Parent;
		if ( parent < 0 ) return local - away;
		// World back into the parent's space: its rows are the local axes.
		var m = world[parent];
		float Along( int row )
		{
			var axis = m.Row( row );
			float square = axis.X * axis.X + axis.Y * axis.Y + axis.Z * axis.Z;
			return square > 1e-8f ? (away.X * axis.X + away.Y * axis.Y + away.Z * axis.Z) / square : 0;
		}
		return local - new V3( Along( 0 ), Along( 1 ), Along( 2 ) );
	}

	static V3 Flat( V3 v ) => new( v.X, 0, v.Z );
}
