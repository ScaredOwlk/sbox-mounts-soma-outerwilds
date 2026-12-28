using System;
using System.IO;

namespace OverlordMount.Formats;

public sealed record MaterialData( byte Class, string Color, string Normal, string Mask, byte Blend );

public sealed record TextureData( int Width, int Height, byte[] Rgba );

public static class Surface
{
	public static MaterialData Material( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		byte type = asset.Class0;
		string Slot( uint id ) => s.List( f.Find( id ) ) is { } l && l.Find( 20 ) is { } c ? Library.Qualify( s.Str( c ), asset.Chunk ) : "";
		string normal = type is 36 or 38 or 54 ? Slot( 42 ) : type is 10 or 18 or 42 ? Slot( 50 ) : "";
		string mask = type is 36 or 38 or 54 ? Slot( 44 ) : "";
		byte blend = f.Find( 40 ) is { Size: 1 } b ? s.U8( b.Start ) : (byte)0;
		return new( type, Slot( 30 ), normal, mask, blend );
	}

	/// <summary>Top level of a texture (the first face of a cube map), as RGBA.</summary>
	public static TextureData Texture( Asset asset )
	{
		var (s, f) = Pack.Load( asset );
		var holder = s.List( s.List( f.Find( 1 ) )?.Find( 20 ) )?.Find( 1 );
		if ( s.List( holder ) is not { Entries.Count: > 0 } levels ) throw new InvalidDataException( "Texture without levels" );
		var (_, level) = s.Record( levels.Entries[0] );
		if ( level?.Find( 20 ) is not { } we || level.Find( 21 ) is not { } he || level.Find( 22 ) is not { } pe || level.Find( 23 ) is not { } fe )
			throw new InvalidDataException( "Incomplete texture level" );
		int w = s.Int( we ), h = s.Int( he ), code = s.Int( fe );
		if ( w <= 0 || h <= 0 || w > 8192 || h > 8192 ) throw new InvalidDataException( "Bad texture size" );
		return new( w, h, Decode( s.Bytes( pe ), w, h, code ) );
	}

	/// <summary>
	/// Rebuild a three channel tangent normal map. The game keeps x in alpha and y in green; a few pictures
	/// are already the usual blue kind (opaque, blue on average), which are passed through.
	/// </summary>
	public static TextureData Normals( TextureData source )
	{
		var src = source.Rgba;
		long blue = 0;
		bool opaque = true;
		for ( int i = 0; i < src.Length; i += 4 )
		{
			blue += src[i + 2];
			opaque &= src[i + 3] >= 250;
		}
		bool usual = opaque && blue / (src.Length / 4) > 180;
		var dst = new byte[src.Length];
		for ( int i = 0; i < src.Length; i += 4 )
		{
			if ( usual )
			{
				dst[i] = src[i]; dst[i + 1] = src[i + 1]; dst[i + 2] = src[i + 2];
			}
			else
			{
				float x = src[i + 3] / 127.5f - 1, y = src[i + 1] / 127.5f - 1;
				float z = MathF.Sqrt( MathF.Max( 0, 1 - x * x - y * y ) );
				dst[i] = src[i + 3]; dst[i + 1] = src[i + 1]; dst[i + 2] = (byte)((z + 1) * 127.5f);
			}
			dst[i + 3] = 255;
		}
		return new( source.Width, source.Height, dst );
	}

	/// <summary>Format codes: 3 BGR, 5 BGRA, 7 DXT1, 9 DXT3, 11 DXT5. Plain rows are padded to 8 bytes.</summary>
	public static byte[] Decode( byte[] src, int w, int h, int code )
	{
		var dst = new byte[w * h * 4];
		if ( code is 3 or 5 )
		{
			int bpp = code == 3 ? 3 : 4, pitch = (w * bpp + 7) & ~7;
			if ( src.Length < (long)pitch * h ) throw new InvalidDataException( "Short texture" );
			for ( int y = 0; y < h; y++ )
				for ( int x = 0; x < w; x++ )
				{
					int a = y * pitch + x * bpp, b = (y * w + x) * 4;
					dst[b] = src[a + 2]; dst[b + 1] = src[a + 1]; dst[b + 2] = src[a]; dst[b + 3] = bpp == 4 ? src[a + 3] : (byte)255;
				}
			return dst;
		}
		if ( code is not (7 or 9 or 11) ) throw new InvalidDataException( $"Texture format {code}" );
		int blockSize = code == 7 ? 8 : 16, bw = (w + 3) / 4, bh = (h + 3) / 4;
		if ( src.Length < (long)bw * bh * blockSize ) throw new InvalidDataException( "Short texture" );
		Span<byte> colors = stackalloc byte[16];
		Span<byte> alphas = stackalloc byte[8];
		for ( int by = 0; by < bh; by++ )
			for ( int bx = 0; bx < bw; bx++ )
			{
				int block = (by * bw + bx) * blockSize, color = block + (code == 7 ? 0 : 8);
				int c0 = src[color] | src[color + 1] << 8, c1 = src[color + 2] | src[color + 3] << 8;
				Expand( c0, colors );
				Expand( c1, colors[4..] );
				bool three = code == 7 && c0 <= c1;
				for ( int i = 0; i < 3; i++ )
				{
					colors[8 + i] = (byte)(three ? (colors[i] + colors[4 + i]) / 2 : (2 * colors[i] + colors[4 + i]) / 3);
					colors[12 + i] = (byte)(three ? 0 : (colors[i] + 2 * colors[4 + i]) / 3);
				}
				colors[11] = 255;
				colors[15] = (byte)(three ? 0 : 255);
				uint bits = BitConverter.ToUInt32( src, color + 4 );
				ulong alphaBits = 0;
				if ( code == 9 ) alphaBits = BitConverter.ToUInt64( src, block );
				if ( code == 11 )
				{
					int a0 = src[block], a1 = src[block + 1];
					alphas[0] = (byte)a0;
					alphas[1] = (byte)a1;
					for ( int i = 1; i < 7; i++ )
						alphas[i + 1] = a0 > a1 ? (byte)(((7 - i) * a0 + i * a1) / 7)
							: i < 5 ? (byte)(((5 - i) * a0 + i * a1) / 5) : (byte)(i == 5 ? 0 : 255);
					for ( int i = 0; i < 6; i++ ) alphaBits |= (ulong)src[block + 2 + i] << (8 * i);
				}
				for ( int i = 0; i < 16; i++ )
				{
					int x = bx * 4 + i % 4, y = by * 4 + i / 4;
					if ( x >= w || y >= h ) continue;
					int c = (int)(bits >> (2 * i) & 3) * 4, d = (y * w + x) * 4;
					dst[d] = colors[c]; dst[d + 1] = colors[c + 1]; dst[d + 2] = colors[c + 2];
					dst[d + 3] = code switch
					{
						9 => (byte)((alphaBits >> (4 * i) & 15) * 17),
						11 => alphas[(int)(alphaBits >> (3 * i) & 7)],
						_ => colors[c + 3]
					};
				}
			}
		return dst;
	}

	static void Expand( int c, Span<byte> to )
	{
		int r = c >> 11, g = c >> 5 & 63, b = c & 31;
		to[0] = (byte)(r << 3 | r >> 2);
		to[1] = (byte)(g << 2 | g >> 4);
		to[2] = (byte)(b << 3 | b >> 2);
		to[3] = 255;
	}
}
