using System;

namespace OverlordMount.Formats;

// Game space: Y up, +Z forward, right handed. Row vector matrices, translation in the last row.
public record struct V2( float X, float Y );
public record struct V3( float X, float Y, float Z )
{
	public static V3 operator +( V3 a, V3 b ) => new( a.X + b.X, a.Y + b.Y, a.Z + b.Z );
	public static V3 operator -( V3 a, V3 b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z );
	public static V3 operator *( V3 a, float f ) => new( a.X * f, a.Y * f, a.Z * f );
	public float Length => MathF.Sqrt( X * X + Y * Y + Z * Z );
	public V3 Normal => Length > 1e-8f ? this * (1 / Length) : default;
}

public record struct Q( float X, float Y, float Z, float W )
{
	public static readonly Q Identity = new( 0, 0, 0, 1 );
	public Q Conjugate => new( -X, -Y, -Z, W );
}

public sealed class M4
{
	public readonly float[] M = new float[16];
	public static M4 Identity { get { var r = new M4(); r.M[0] = r.M[5] = r.M[10] = r.M[15] = 1; return r; } }
	public float this[int row, int col] { get => M[row * 4 + col]; set => M[row * 4 + col] = value; }

	public static M4 operator *( M4 a, M4 b )
	{
		var r = new M4();
		for ( int i = 0; i < 4; i++ )
			for ( int j = 0; j < 4; j++ )
				for ( int k = 0; k < 4; k++ )
					r[i, j] += a[i, k] * b[k, j];
		return r;
	}

	public V3 Point( V3 v ) => new(
		v.X * M[0] + v.Y * M[4] + v.Z * M[8] + M[12],
		v.X * M[1] + v.Y * M[5] + v.Z * M[9] + M[13],
		v.X * M[2] + v.Y * M[6] + v.Z * M[10] + M[14] );

	public V3 Direction( V3 v ) => new V3(
		v.X * M[0] + v.Y * M[4] + v.Z * M[8],
		v.X * M[1] + v.Y * M[5] + v.Z * M[9],
		v.X * M[2] + v.Y * M[6] + v.Z * M[10] ).Normal;

	public V3 Row( int row ) => new( M[row * 4], M[row * 4 + 1], M[row * 4 + 2] );

	/// <summary>Skin space onto game space: (x, y, z) -> (x, -z, y).</summary>
	public static M4 SkinToGame()
	{
		var r = Identity;
		r[1, 1] = 0; r[1, 2] = 1; r[2, 1] = -1; r[2, 2] = 0;
		return r;
	}

	/// <summary>Row vector rotation matrix of a quaternion.</summary>
	public static M4 From( Q q )
	{
		var m = Identity;
		m[0, 0] = 1 - 2 * (q.Y * q.Y + q.Z * q.Z); m[0, 1] = 2 * (q.X * q.Y + q.Z * q.W); m[0, 2] = 2 * (q.X * q.Z - q.Y * q.W);
		m[1, 0] = 2 * (q.X * q.Y - q.Z * q.W); m[1, 1] = 1 - 2 * (q.X * q.X + q.Z * q.Z); m[1, 2] = 2 * (q.Y * q.Z + q.X * q.W);
		m[2, 0] = 2 * (q.X * q.Z + q.Y * q.W); m[2, 1] = 2 * (q.Y * q.Z - q.X * q.W); m[2, 2] = 1 - 2 * (q.X * q.X + q.Y * q.Y);
		return m;
	}

	/// <summary>Quaternion of the rotation part, scale removed.</summary>
	public Q Rotation()
	{
		V3 x = Row( 0 ).Normal, y = Row( 1 ).Normal, z = Row( 2 ).Normal;
		float trace = x.X + y.Y + z.Z, s;
		if ( trace > 0 )
		{
			s = MathF.Sqrt( trace + 1 ) * 2;
			return new( (y.Z - z.Y) / s, (z.X - x.Z) / s, (x.Y - y.X) / s, s / 4 );
		}
		if ( x.X > y.Y && x.X > z.Z )
		{
			s = MathF.Sqrt( 1 + x.X - y.Y - z.Z ) * 2;
			return new( s / 4, (x.Y + y.X) / s, (z.X + x.Z) / s, (y.Z - z.Y) / s );
		}
		if ( y.Y > z.Z )
		{
			s = MathF.Sqrt( 1 + y.Y - x.X - z.Z ) * 2;
			return new( (x.Y + y.X) / s, s / 4, (y.Z + z.Y) / s, (z.X - x.Z) / s );
		}
		s = MathF.Sqrt( 1 + z.Z - x.X - y.Y ) * 2;
		return new( (z.X + x.Z) / s, (y.Z + z.Y) / s, s / 4, (x.Y - y.X) / s );
	}
}
