namespace Unity;

/// <summary>Outer Wilds colours its clothing by multiplying a diffuse map by a tint map of the same layout.</summary>
internal static class TintBlend
{
	public static Texture Create( UnityData data, ObjectRef diffuse, ObjectRef tint )
	{
		try
		{
			if ( !Pixels.Decode( data, diffuse, out int width, out int height, out var main, out _ ) || !Pixels.Decode( data, tint, out int tintWidth, out int tintHeight, out var colors, out _ ) ) return null;
			var rgba = new byte[width * height * 4];
			for ( int y = 0; y < height; y++ )
			{
				for ( int x = 0; x < width; x++ )
				{
					int to = (y * width + x) * 4, from = (y * tintHeight / height * tintWidth + x * tintWidth / width) * 4;
					for ( int c = 0; c < 3; c++ ) rgba[to + c] = (byte)(main[to + c] * colors[from + c] / 255);
					rgba[to + 3] = main[to + 3];
				}
			}
			return Pixels.Create( $"unity/blended/{diffuse.Id}_{tint.Id}", width, height, rgba );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Couldn't blend a tint map: {e.Message}" );
			return null;
		}
	}
}
