using System;

namespace Soma;

/// <summary>
/// A small CPU-side DDS decoder. The engine's own loader keeps textures on the GPU, but SOMA's maps need
/// channels repacked (BC5 normals, gloss to roughness, diffuse alpha to a mask), which needs the pixels.
/// Only the top mip is decoded; <see cref="Rgba.WithMips"/> rebuilds the chain.
/// </summary>
internal static class SomaDds
{
	internal sealed class Rgba
	{
		public int Width, Height;
		public byte[] Data; // RGBA8, row-major, top row first

		/// <summary>
		/// Every mip, smallest first. That's the order the engine's texture builder takes (its own DDS loader reverses a DDS's
		/// largest-first order); largest-first scrambles the mips and shows other levels' content at a distance.
		/// </summary>
		public byte[] WithMips( out int mipCount )
		{
			var chain = new System.Collections.Generic.List<byte[]>();
			var w = Width; var h = Height; var src = Data;
			chain.Add( src );
			while ( w > 1 || h > 1 )
			{
				var nw = Math.Max( 1, w / 2 ); var nh = Math.Max( 1, h / 2 );
				var dst = new byte[nw * nh * 4];
				for ( int y = 0; y < nh; y++ )
					for ( int x = 0; x < nw; x++ )
						for ( int c = 0; c < 4; c++ )
						{
							int x0 = Math.Min( x * 2, w - 1 ), x1 = Math.Min( x * 2 + 1, w - 1 );
							int y0 = Math.Min( y * 2, h - 1 ), y1 = Math.Min( y * 2 + 1, h - 1 );
							int sum = src[(y0 * w + x0) * 4 + c] + src[(y0 * w + x1) * 4 + c] + src[(y1 * w + x0) * 4 + c] + src[(y1 * w + x1) * 4 + c];
							dst[(y * nw + x) * 4 + c] = (byte)((sum + 2) / 4);
						}
				chain.Add( dst );
				src = dst; w = nw; h = nh;
			}

			mipCount = chain.Count;
			var all = new byte[chain.Sum( c => c.Length )];
			var off = 0;
			for ( var i = chain.Count - 1; i >= 0; i-- ) { Buffer.BlockCopy( chain[i], 0, all, off, chain[i].Length ); off += chain[i].Length; }
			return all;
		}
	}

	enum Kind { Bc1, Bc2, Bc3, Bc4, Bc5, Raw }

	public static Rgba Decode( byte[] file )
	{
		if ( file.Length < 128 || BitConverter.ToUInt32( file, 0 ) != 0x20534444u )
			throw new FormatException( "Not a DDS file." );

		int height = (int)BitConverter.ToUInt32( file, 12 );
		int width = (int)BitConverter.ToUInt32( file, 16 );
		uint pfFlags = BitConverter.ToUInt32( file, 80 );
		string fourCc = System.Text.Encoding.ASCII.GetString( file, 84, 4 );
		uint bits = BitConverter.ToUInt32( file, 88 );
		uint rMask = BitConverter.ToUInt32( file, 92 ), gMask = BitConverter.ToUInt32( file, 96 ), bMask = BitConverter.ToUInt32( file, 100 ), aMask = BitConverter.ToUInt32( file, 104 );
		int offset = 128;
		Kind kind;

		if ( (pfFlags & 4) != 0 )
		{
			switch ( fourCc )
			{
				case "DXT1": kind = Kind.Bc1; break;
				case "DXT2": case "DXT3": kind = Kind.Bc2; break;
				case "DXT4": case "DXT5": kind = Kind.Bc3; break;
				case "ATI1": case "BC4U": kind = Kind.Bc4; break;
				case "ATI2": case "BC5U": kind = Kind.Bc5; break;
				case "DX10":
					var dxgi = BitConverter.ToUInt32( file, 128 );
					offset += 20;
					kind = dxgi switch
					{
						70 or 71 or 72 => Kind.Bc1,
						73 or 74 or 75 => Kind.Bc2,
						76 or 77 or 78 => Kind.Bc3,
						79 or 80 or 81 => Kind.Bc4,
						82 or 83 or 84 => Kind.Bc5,
						_ => throw new NotSupportedException( $"DXGI format {dxgi}" ),
					};
					break;
				default: throw new NotSupportedException( $"DDS format {fourCc}" );
			}
		}
		else if ( (pfFlags & 0x40) != 0 || (pfFlags & 0x2) != 0 ) kind = Kind.Raw;
		else throw new NotSupportedException( "DDS pixel format" );

		var result = new Rgba { Width = width, Height = height, Data = new byte[width * height * 4] };
		var px = result.Data;

		if ( kind == Kind.Raw )
		{
			int bytes = (int)bits / 8;
			for ( int i = 0; i < width * height; i++ )
			{
				uint v = 0;
				for ( int b = 0; b < bytes; b++ ) v |= (uint)file[offset + i * bytes + b] << (8 * b);
				px[i * 4 + 0] = Extract( v, rMask );
				px[i * 4 + 1] = Extract( v, gMask );
				px[i * 4 + 2] = Extract( v, bMask );
				px[i * 4 + 3] = aMask == 0 ? (byte)255 : Extract( v, aMask );
			}
			return result;
		}

		int blockSize = kind is Kind.Bc1 or Kind.Bc4 ? 8 : 16;
		int bw = (width + 3) / 4, bh = (height + 3) / 4;
		var block = new byte[16 * 4];
		var chan = new byte[16];

		for ( int by = 0; by < bh; by++ )
			for ( int bx = 0; bx < bw; bx++ )
			{
				int p = offset + (by * bw + bx) * blockSize;
				Array.Clear( block );

				switch ( kind )
				{
					case Kind.Bc1: Color( file, p, block, true ); break;
					case Kind.Bc2:
						Color( file, p + 8, block, false );
						for ( int i = 0; i < 16; i++ )
						{
							int nib = (file[p + i / 2] >> ((i & 1) * 4)) & 15;
							block[i * 4 + 3] = (byte)(nib * 17);
						}
						break;
					case Kind.Bc3:
						Color( file, p + 8, block, false );
						Alpha( file, p, chan );
						for ( int i = 0; i < 16; i++ ) block[i * 4 + 3] = chan[i];
						break;
					case Kind.Bc4:
						Alpha( file, p, chan );
						for ( int i = 0; i < 16; i++ ) { block[i * 4] = block[i * 4 + 1] = block[i * 4 + 2] = chan[i]; block[i * 4 + 3] = 255; }
						break;
					case Kind.Bc5:
						Alpha( file, p, chan );
						for ( int i = 0; i < 16; i++ ) { block[i * 4] = chan[i]; block[i * 4 + 3] = 255; }
						Alpha( file, p + 8, chan );
						for ( int i = 0; i < 16; i++ ) block[i * 4 + 1] = chan[i];
						break;
				}

				for ( int i = 0; i < 16; i++ )
				{
					int x = bx * 4 + (i & 3), y = by * 4 + (i >> 2);
					if ( x >= width || y >= height ) continue;
					Buffer.BlockCopy( block, i * 4, px, (y * width + x) * 4, 4 );
				}
			}

		return result;
	}

	static byte Extract( uint v, uint mask )
	{
		if ( mask == 0 ) return 0;
		int shift = 0;
		while ( (mask >> shift & 1) == 0 ) shift++;
		uint max = mask >> shift;
		return (byte)(((v & mask) >> shift) * 255 / max);
	}

	static void Color( byte[] f, int p, byte[] outRgba, bool allowAlpha )
	{
		int c0 = f[p] | f[p + 1] << 8, c1 = f[p + 2] | f[p + 3] << 8;
		var pal = new byte[4][];
		pal[0] = Rgb565( c0 );
		pal[1] = Rgb565( c1 );
		if ( c0 > c1 || !allowAlpha )
		{
			pal[2] = new[] { (byte)((2 * pal[0][0] + pal[1][0]) / 3), (byte)((2 * pal[0][1] + pal[1][1]) / 3), (byte)((2 * pal[0][2] + pal[1][2]) / 3) };
			pal[3] = new[] { (byte)((pal[0][0] + 2 * pal[1][0]) / 3), (byte)((pal[0][1] + 2 * pal[1][1]) / 3), (byte)((pal[0][2] + 2 * pal[1][2]) / 3) };
		}
		else
		{
			pal[2] = new[] { (byte)((pal[0][0] + pal[1][0]) / 2), (byte)((pal[0][1] + pal[1][1]) / 2), (byte)((pal[0][2] + pal[1][2]) / 2) };
			pal[3] = new byte[3];
		}

		uint idx = BitConverter.ToUInt32( f, p + 4 );
		for ( int i = 0; i < 16; i++ )
		{
			int s = (int)(idx >> (2 * i)) & 3;
			outRgba[i * 4] = pal[s][0]; outRgba[i * 4 + 1] = pal[s][1]; outRgba[i * 4 + 2] = pal[s][2];
			outRgba[i * 4 + 3] = (allowAlpha && c0 <= c1 && s == 3) ? (byte)0 : (byte)255;
		}
	}

	static byte[] Rgb565( int c ) => new[]
	{
		(byte)(((c >> 11) & 31) * 255 / 31), (byte)(((c >> 5) & 63) * 255 / 63), (byte)((c & 31) * 255 / 31),
	};

	static void Alpha( byte[] f, int p, byte[] outChan )
	{
		int a0 = f[p], a1 = f[p + 1];
		var pal = new int[8];
		pal[0] = a0; pal[1] = a1;
		if ( a0 > a1 )
			for ( int i = 1; i <= 6; i++ ) pal[i + 1] = ((7 - i) * a0 + i * a1) / 7;
		else
		{
			for ( int i = 1; i <= 4; i++ ) pal[i + 1] = ((5 - i) * a0 + i * a1) / 5;
			pal[6] = 0; pal[7] = 255;
		}

		ulong bitsAll = 0;
		for ( int i = 0; i < 6; i++ ) bitsAll |= (ulong)f[p + 2 + i] << (8 * i);
		for ( int i = 0; i < 16; i++ ) outChan[i] = (byte)pal[(int)(bitsAll >> (3 * i)) & 7];
	}
}
