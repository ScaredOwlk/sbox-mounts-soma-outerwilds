using System;
using Soma.Collada;
using NMat = System.Numerics.Matrix4x4;
using NQuat = System.Numerics.Quaternion;
using NVec3 = System.Numerics.Vector3;

namespace Soma;

/// <summary>The maths behind baking HPL animation clips, kept free of engine types so it can be tested on its own.</summary>
public static class SomaAnimMath
{
	/// <summary>
	/// Clips often carry a long tail of identical keys after the real motion (the Puppet's walk is 2 seconds of walking and then
	/// 4 seconds of standing still). The time the last channel stops changing is where the loop really ends.
	/// </summary>
	public static float ActiveEnd( IEnumerable<DaeChannel> channels )
	{
		var end = 0f;
		foreach ( var channel in channels )
		{
			var n = channel.Times.Length;
			if ( n == 0 ) continue;

			// Walk back over the keys that match the last one.
			var key = n - 1;
			while ( key > 0 && SameKey( channel, key - 1, n - 1 ) ) key--;
			end = MathF.Max( end, channel.Times[key] );
		}
		return end;
	}

	static bool SameKey( DaeChannel channel, int a, int b )
	{
		for ( var k = 0; k < channel.Stride; k++ )
			if ( MathF.Abs( channel.Values[a * channel.Stride + k] - channel.Values[b * channel.Stride + k] ) > 1e-4f ) return false;
		return true;
	}

	/// <summary>
	/// Shortest time after the start at which every channel is back near its first pose, after having moved away from it.
	/// Some clips hold one cycle, a pause, then another burst of motion; looping the whole thing makes the walk stutter.
	/// Returns 0 if no such point exists.
	/// </summary>
	public static float LoopPeriod( IReadOnlyList<DaeChannel> channels, float start, float duration, float tolerance = 0.5f, float moved = 2f )
	{
		Span<float> a = stackalloc float[16];
		Span<float> b = stackalloc float[16];
		var left = false;
		for ( var t = 1f / 30f; t <= duration; t += 1f / 30f )
		{
			var worst = 0f;
			foreach ( var channel in channels )
			{
				var stride = Math.Min( channel.Stride, 16 );
				channel.Sample( start, a[..stride] );
				channel.Sample( start + t, b[..stride] );
				for ( var k = 0; k < stride; k++ ) worst = MathF.Max( worst, MathF.Abs( a[k] - b[k] ) );
			}
			if ( worst > moved ) left = true;
			else if ( left && worst < tolerance ) return t;
		}
		return 0f;
	}

	/// <summary>
	/// True if the pose at <paramref name="end"/> is much closer to the first pose than to the one a frame earlier, which is what a
	/// looping clip whose last key repeats its first looks like even when exported values drift a little.
	/// </summary>
	public static bool LoopsBack( IEnumerable<DaeChannel> channels, float start, float end )
	{
		Span<float> a = stackalloc float[16];
		Span<float> b = stackalloc float[16];
		Span<float> c = stackalloc float[16];
		float toStart = 0f, toPrevious = 0f;
		foreach ( var channel in channels )
		{
			var stride = Math.Min( channel.Stride, 16 );
			channel.Sample( start, a[..stride] );
			channel.Sample( end, b[..stride] );
			channel.Sample( end - 1f / 30f, c[..stride] );
			for ( var k = 0; k < stride; k++ )
			{
				toStart = MathF.Max( toStart, MathF.Abs( a[k] - b[k] ) );
				toPrevious = MathF.Max( toPrevious, MathF.Abs( c[k] - b[k] ) );
			}
		}
		return toStart <= 1e-3f || toStart < toPrevious * 0.25f;
	}

	/// <summary>True if every channel is back where it started at <paramref name="end"/>, so the clip repeats without a jump.</summary>
	public static bool IsSeamless( IEnumerable<DaeChannel> channels, float start, float end )
	{
		Span<float> a = stackalloc float[16];
		Span<float> b = stackalloc float[16];
		foreach ( var channel in channels )
		{
			var stride = Math.Min( channel.Stride, 16 );
			channel.Sample( start, a[..stride] );
			channel.Sample( end, b[..stride] );
			for ( var k = 0; k < stride; k++ )
				if ( MathF.Abs( a[k] - b[k] ) > 1e-3f ) return false;
		}
		return true;
	}

	/// <summary>
	/// Take a uniform scale out of a world matrix, keeping the position. A parent node that scales the whole rig (centimetres to
	/// metres, 0.01) would otherwise shrink every vertex onto its bone, since bones in a model carry no scale.
	/// </summary>
	public static NMat StripScale( NMat m )
	{
		var x = new NVec3( m.M11, m.M12, m.M13 ).Length();
		var y = new NVec3( m.M21, m.M22, m.M23 ).Length();
		var z = new NVec3( m.M31, m.M32, m.M33 ).Length();
		var mean = (x + y + z) / 3f;
		if ( mean < 1e-8f || MathF.Abs( x - mean ) > mean * 0.05f || MathF.Abs( y - mean ) > mean * 0.05f || MathF.Abs( z - mean ) > mean * 0.05f ) return m;
		if ( MathF.Abs( mean - 1f ) < 1e-4f ) return m;

		var inv = 1f / mean;
		return new NMat(
			m.M11 * inv, m.M12 * inv, m.M13 * inv, m.M14,
			m.M21 * inv, m.M22 * inv, m.M23 * inv, m.M24,
			m.M31 * inv, m.M32 * inv, m.M33 * inv, m.M34,
			m.M41, m.M42, m.M43, m.M44 );
	}

	/// <summary>
	/// The entity's MeshRotationOffset (degrees) and MeshPositionOffset (metres), as HPL applies them to a character's mesh:
	/// turn it, then move it. The animations of some characters are exported facing sideways and these put them right.
	/// <paramref name="meter"/> is the size of a Collada unit in metres.
	/// </summary>
	public static NMat MeshOffset( NVec3 rotationDegrees, NVec3 positionMetres, float meter )
	{
		const float Rad = MathF.PI / 180f;
		var turn = Soma.Maps.SomaSpace.HplRotation( rotationDegrees * Rad );
		var move = positionMetres / MathF.Max( meter, 1e-6f );
		return NMat.CreateFromQuaternion( turn ) * NMat.CreateTranslation( move );
	}
}
