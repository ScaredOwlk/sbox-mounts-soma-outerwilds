namespace Unity;

/// <summary>Unity's material maps, rebuilt in the layout the engine's shader reads.</summary>
internal static class MapPacking
{
	/// <summary>
	/// The engine keeps a material's normal and roughness in one texture: the normal hemi-octahedron packed in red and green,
	/// and the roughness in blue. Unity packs a normal as DXT5nm, with the x in the alpha channel. Its green already points
	/// the way the engine wants. Smoothness comes from the alpha of the metallic or specular map, or from the blue of the
	/// maps that end in taos, or else from the material's own number.
	/// </summary>
	public static Texture NormalRoughness( GameMount mount, ObjectRef normal, ObjectRef gloss, float glossScale, float smoothness, float bumpScale )
	{
		var key = $"normal {gloss.File?.Name} {gloss.Id} {smoothness} {bumpScale}";
		return mount.Derived( key, normal, glossScale, 0, ( data, source ) =>
		{
			var smoothMap = mount.Upgrade( gloss );
			int width = 4, height = 4, smoothWidth = 0, smoothHeight = 0;
			byte[] normals = null, smooths = null;
			ImageFormat format = default, smoothFormat = default;
			if ( Pixels.Decode( data, source, out int w, out int h, out var rgba, out format ) ) (width, height, normals) = (w, h, rgba);
			else if ( !source.IsNull ) Log.Warning( $"Can't decode the normal map {mount.TextureName( source )}." );
			if ( Pixels.Decode( data, smoothMap, out smoothWidth, out smoothHeight, out smooths, out smoothFormat ) && normals is null )
				(width, height) = (smoothWidth, smoothHeight);

			bool taos = smooths is not null && mount.TextureName( smoothMap ).EndsWith( "_taos", StringComparison.OrdinalIgnoreCase );
			bool hasAlpha = smoothFormat is ImageFormat.DXT5 or ImageFormat.RGBA8888 or ImageFormat.BGRA8888;
			var result = new byte[width * height * 4];
			for ( int y = 0; y < height; y++ )
			{
				for ( int x = 0; x < width; x++ )
				{
					int to = (y * width + x) * 4;
					float nx = 0, ny = 0;
					if ( normals is not null )
					{
						nx = (normals[format == ImageFormat.DXT5 ? to + 3 : to] / 255f * 2 - 1) * bumpScale;
						ny = (normals[to + 1] / 255f * 2 - 1) * bumpScale;
					}
					float nz = MathF.Sqrt( Math.Max( 1 - nx * nx - ny * ny, 0 ) );
					float sum = Math.Abs( nx ) + Math.Abs( ny ) + nz;
					float px = nx / sum, py = ny / sum;

					float smooth = smoothness;
					if ( smooths is not null )
					{
						int from = (y * smoothHeight / height * smoothWidth + x * smoothWidth / width) * 4;
						if ( taos ) smooth = smooths[from + 2] / 255f;
						else if ( hasAlpha ) smooth = smooths[from + 3] / 255f * glossScale;
					}

					result[to] = Byte( (px + py + 1.00392163f) / 2 );
					result[to + 1] = Byte( (px - py + 1.00392163f) / 2 );
					result[to + 2] = Byte( 1 - smooth );
					result[to + 3] = 255;
				}
			}
			return Pixels.Create( $"unity/{key}/{source.Id}", width, height, result );

			static byte Byte( float value ) => (byte)MathF.Round( Math.Clamp( value, 0, 1 ) * 255 );
		} );
	}

	/// <summary>The average of a texture's red channel, which is where Unity keeps the metalness.</summary>
	public static float Metalness( GameMount mount, ObjectRef source )
	{
		if ( !Pixels.Decode( mount.Data, mount.Upgrade( source ), out _, out _, out var rgba, out _ ) ) return 0;
		long sum = 0;
		for ( int i = 0; i < rgba.Length; i += 4 ) sum += rgba[i];
		return sum / (rgba.Length / 4 * 255f);
	}

	/// <summary>One channel of a texture, as a grey texture.</summary>
	public static Texture Channel( GameMount mount, ObjectRef source, int channel ) => mount.Derived( $"channel{channel}", source, 0, 0, ( data, asset ) =>
	{
		if ( !Pixels.Decode( data, asset, out int width, out int height, out var rgba, out _ ) ) return null;
		for ( int i = 0; i < rgba.Length; i += 4 )
		{
			var grey = rgba[i + channel];
			(rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (grey, grey, grey, (byte)255);
		}
		return Pixels.Create( $"unity/channel{channel}/{asset.Id}", width, height, rgba );
	} );
}
