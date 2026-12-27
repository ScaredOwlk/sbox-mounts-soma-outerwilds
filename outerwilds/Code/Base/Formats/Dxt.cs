using System.Buffers.Binary;

namespace Unity;

/// <summary>Decodes DXT1 and DXT5 blocks to RGBA, for the few textures that are blended on the CPU.</summary>
internal static class Dxt
{
	public static byte[] Decode( ReadOnlySpan<byte> source, int width, int height, bool alpha )
	{
		var rgba = new byte[width * height * 4];
		int blocksX = (width + 3) / 4, blocksY = (height + 3) / 4, stride = alpha ? 16 : 8;
		Span<byte> alphas = stackalloc byte[8];
		Span<byte> colors = stackalloc byte[16];
		for ( int by = 0; by < blocksY; by++ )
		{
			for ( int bx = 0; bx < blocksX; bx++ )
			{
				var block = source.Slice( (by * blocksX + bx) * stride, stride );
				var color = alpha ? block[8..] : block;
				ulong alphaBits = 0;
				if ( alpha )
				{
					int a0 = block[0], a1 = block[1];
					alphas[0] = (byte)a0;
					alphas[1] = (byte)a1;
					if ( a0 > a1 )
						for ( int i = 1; i < 7; i++ ) alphas[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
					else
					{
						for ( int i = 1; i < 5; i++ ) alphas[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5);
						alphas[6] = 0;
						alphas[7] = 255;
					}
					alphaBits = BinaryPrimitives.ReadUInt64LittleEndian( block ) >> 16;
				}

				int c0 = BinaryPrimitives.ReadUInt16LittleEndian( color ), c1 = BinaryPrimitives.ReadUInt16LittleEndian( color[2..] );
				Unpack565( c0, colors[..4] );
				Unpack565( c1, colors[4..8] );
				// Only DXT1 can choose three colours and a transparent one.
				bool four = alpha || c0 > c1;
				for ( int i = 0; i < 3; i++ )
				{
					colors[8 + i] = (byte)(four ? (2 * colors[i] + colors[4 + i]) / 3 : (colors[i] + colors[4 + i]) / 2);
					colors[12 + i] = (byte)(four ? (colors[i] + 2 * colors[4 + i]) / 3 : 0);
				}

				uint indices = BinaryPrimitives.ReadUInt32LittleEndian( color[4..] );
				for ( int py = 0; py < 4; py++ )
				{
					for ( int px = 0; px < 4; px++ )
					{
						int x = bx * 4 + px, y = by * 4 + py;
						if ( x >= width || y >= height ) continue;
						int pixel = py * 4 + px, index = (int)(indices >> (2 * pixel)) & 3, to = (y * width + x) * 4;
						rgba[to] = colors[index * 4];
						rgba[to + 1] = colors[index * 4 + 1];
						rgba[to + 2] = colors[index * 4 + 2];
						rgba[to + 3] = alpha ? alphas[(int)(alphaBits >> (3 * pixel)) & 7] : (byte)(!four && index == 3 ? 0 : 255);
					}
				}
			}
		}
		return rgba;
	}

	static void Unpack565( int color, Span<byte> rgb )
	{
		rgb[0] = (byte)(((color >> 11) & 31) * 255 / 31);
		rgb[1] = (byte)(((color >> 5) & 63) * 255 / 63);
		rgb[2] = (byte)((color & 31) * 255 / 31);
		rgb[3] = 255;
	}
}
