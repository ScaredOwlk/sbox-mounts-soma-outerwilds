namespace Unity;

/// <summary>Textures that are rebuilt on the CPU, and the few formats that can be read for it.</summary>
internal static class Pixels
{
	/// <summary>The most pixels a texture can have and still be rebuilt.</summary>
	const int Limit = 4096 * 4096;

	/// <summary>The largest mip of a texture as RGBA, as Unity stores it with the first row at the bottom.</summary>
	public static bool Decode( UnityData data, ObjectRef asset, out int width, out int height, out byte[] rgba, out ImageFormat format )
	{
		(width, height, rgba, format) = (0, 0, null, default);
		if ( asset.IsNull || asset.Class != ClassId.Texture2D ) return false;
		var texture = new TextureData( data, asset );
		if ( texture.Faces != 1 || texture.Width * texture.Height > Limit ) return false;
		(width, height, format) = (texture.Width, texture.Height, texture.Format);
		var top = texture.Pixels.AsSpan( 0, texture.MipSize( 0 ) );
		switch ( format )
		{
			case ImageFormat.DXT1:
				rgba = Dxt.Decode( top, width, height, false );
				return true;
			case ImageFormat.DXT5:
				rgba = Dxt.Decode( top, width, height, true );
				return true;
			case ImageFormat.RGBA8888:
				rgba = top.ToArray();
				return true;
			case ImageFormat.BGRA8888:
				rgba = top.ToArray();
				for ( int i = 0; i < rgba.Length; i += 4 ) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
				return true;
			default:
				return false;
		}
	}

	/// <summary>A texture with all its mips, which are made by averaging.</summary>
	public static Texture Create( string name, int width, int height, byte[] rgba )
	{
		var levels = new List<byte[]> { rgba };
		for ( int w = width, h = height; w > 1 || h > 1; )
		{
			int nw = Math.Max( w / 2, 1 ), nh = Math.Max( h / 2, 1 );
			var next = new byte[nw * nh * 4];
			var last = levels[^1];
			for ( int y = 0; y < nh; y++ )
			{
				for ( int x = 0; x < nw; x++ )
				{
					for ( int c = 0; c < 4; c++ )
					{
						int sum = 0;
						for ( int i = 0; i < 4; i++ )
							sum += last[(Math.Min( y * 2 + (i >> 1), h - 1 ) * w + Math.Min( x * 2 + (i & 1), w - 1 )) * 4 + c];
						next[(y * nw + x) * 4 + c] = (byte)(sum / 4);
					}
				}
			}
			levels.Add( next );
			(w, h) = (nw, nh);
		}
		// s&box wants every mip, from the smallest up.
		levels.Reverse();
		return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( name ).WithMips( levels.Count ).WithStaticUsage().WithData( levels.SelectMany( l => l ).ToArray() ).Finish();
	}
}
