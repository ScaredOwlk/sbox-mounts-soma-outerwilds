using System;
using System.Collections.Concurrent;

namespace Soma;

/// <summary>
/// Builds s&amp;box materials from HPL3 .mat files.
/// HPL3 resolves a submesh's material by taking its diffuse texture name and swapping the
/// extension for .mat, so lookups here are keyed on that file stem.
/// </summary>
internal sealed class SomaMaterials
{
	readonly SomaMount _host;
	readonly ConcurrentDictionary<string, Lazy<Material>> _materials = new( StringComparer.OrdinalIgnoreCase );
	readonly ConcurrentDictionary<string, Lazy<Texture>> _textures = new( StringComparer.OrdinalIgnoreCase );

	readonly ConcurrentDictionary<string, Lazy<Material>> _decals = new( StringComparer.OrdinalIgnoreCase );

	public SomaMaterials( SomaMount host ) => _host = host;

	/// <summary>The same textures, blended by alpha. A separate material so solid uses of it aren't affected.</summary>
	public Material GetDecal( string hint )
	{
		var stem = string.IsNullOrWhiteSpace( hint ) ? "" : System.IO.Path.GetFileNameWithoutExtension( hint.Replace( '\\', '/' ) );
		return _decals.GetOrAdd( stem, s => new Lazy<Material>( () => Create( s, "soma/decal/", decal: true ) ) ).Value;
	}

	/// <param name="hint">A texture path, material name or .mat path taken from the Collada file.</param>
	public void Clear()
	{
		_materials.Clear();
		_textures.Clear();
		_decals.Clear();
		lock ( _flatLock ) { _flatDefault = _flatGlass = null; }
	}

	public Material Get( string hint )
	{
		var stem = string.IsNullOrWhiteSpace( hint ) ? "" : System.IO.Path.GetFileNameWithoutExtension( hint.Replace( '\\', '/' ) );
		return _materials.GetOrAdd( stem, s => new Lazy<Material>( () => Create( s ) ) ).Value;
	}


	/// <summary>Flip if lit surfaces ever look inverted (bumps read as dents). HPL maps need no flip as they are.</summary>
	const bool FlipNormalY = false;

	/// <summary>How much of a translucent (glass) surface is visible.</summary>
	const float GlassOpacity = 0.18f;

	/// <summary>Cut-out threshold for hair, foliage and other alpha-mapped solids.</summary>
	const float AlphaCutoff = 0.4f;

	enum Pack { Alpha }

	sealed class MatInfo
	{
		public string Diffuse, Normal, Specular, Illum, Alpha;
		public bool Translucent, Additive;
		public float IllumBrightness = 1;
	}

	static MatInfo ReadMat( SomaMount host, string stem )
	{
		var info = new MatInfo();
		var matPath = stem.Length > 0 ? host.Resolve( stem + ".mat" ) : null;
		if ( matPath is null ) return info;

		try
		{
			using var matStream = host.Open( matPath );
			var doc = XEl.Parse( matStream );

			var main = doc.Descendants().FirstOrDefault( e => e.Name == "Main" );
			if ( main is not null )
			{
				string Attr( string n ) => main.Attributes().FirstOrDefault( a => a.Name.Equals( n, StringComparison.OrdinalIgnoreCase ) )?.Value;
				info.Translucent = string.Equals( Attr( "Type" ), "translucent", StringComparison.OrdinalIgnoreCase );
				info.Additive = info.Translucent && string.Equals( Attr( "BlendMode" ), "Add", StringComparison.OrdinalIgnoreCase );
			}

			var units = doc.Descendants().FirstOrDefault( e => e.Name == "TextureUnits" );
			if ( units is not null )
			{
				foreach ( var unit in units.Elements() )
				{
					var file = unit.Attributes().FirstOrDefault( a => a.Name.Equals( "File", StringComparison.OrdinalIgnoreCase ) )?.Value;
					if ( string.IsNullOrWhiteSpace( file ) ) continue;

					switch ( unit.Name.ToLowerInvariant() )
					{
						case "diffuse": info.Diffuse ??= file; break;
						case "nmap": info.Normal ??= file; break;
						case "specular": info.Specular ??= file; break;
						case "illumination": info.Illum ??= file; break;
						case "alpha": info.Alpha ??= file; break;
					}
				}
			}

			foreach ( var v in doc.Descendants().Where( e => e.Name == "Var" ) )
			{
				var name = v.Attributes().FirstOrDefault( a => a.Name == "Name" )?.Value;
				var value = v.Attributes().FirstOrDefault( a => a.Name == "Value" )?.Value;
				if ( name == "IlluminationBrightness" && float.TryParse( value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b ) )
					info.IllumBrightness = b;
			}
		}
		catch ( Exception e ) { Log.Warning( $"[SOMA] Material {stem}: {e.Message}" ); }

		return info;
	}

	Material Create( string stem, string folder = "soma/", bool decal = false )
	{
		var info = ReadMat( _host, stem );

		// No .mat (or no diffuse unit): fall back to a same-name texture.
		info.Diffuse ??= stem.Length > 0 ? stem + ".dds" : null;

		var material = NewMaterial( folder, stem );

		var color = LoadTexture( info.Diffuse );
		if ( color is not null ) material.Set( "g_tColor", color );

		// Slots left unset fall back to the engine's checkerboard, which shows up under ambient light only.
		// SOMA has no baked AO, so everything is set explicitly.
		material.Set( "g_tAmbientOcclusion", Texture.White );
		material.Set( "g_flMetalness", 0.0f );

		// The complex shader reads one texture for both: hemi-octahedral normal in R/G, roughness in B.
		material.Set( "g_tNormal", NormalRoughness( info.Normal, info.Specular, DefaultRoughness ) );

		if ( info.Illum is not null && LoadTexture( info.Illum ) is { } illum )
		{
			// Emission is the illumination map as-is (HPL adds it on top of the lit surface), not tinted by the albedo.
			material.SetFeature( "F_SELF_ILLUM", 1 );
			material.Set( "g_tSelfIllumMask", illum );
			material.Set( "g_vSelfIllumTint", Vector3.One );
			material.Set( "g_flSelfIllumScale", 1.0f );
			material.Set( "g_flSelfIllumBrightness", MathF.Log2( MathF.Max( 0.05f, info.IllumBrightness ) ) );
			material.Set( "g_flSelfIllumAlbedoFactor", 0.0f );
		}

		if ( info.Translucent )
		{
			// Glass and similar: the refraction/cubemap look has no equivalent here, so it's a plain see-through surface.
			material.SetFeature( "F_TRANSLUCENT", 1 );
			material.Set( "g_tTranslucency", Texture.White );
			material.Set( "g_flOpacityScale", GlassOpacity );
			material.Set( "g_tNormal", NormalRoughness( info.Normal, null, GlassRoughness ) );
			if ( info.Additive ) material.SetFeature( "F_ADDITIVE_BLEND", 1 );
		}
		else if ( decal )
		{
			var mask = Packed( info.Alpha ?? info.Diffuse, Pack.Alpha );
			material.SetFeature( "F_TRANSLUCENT", 1 );
			material.Set( "g_tTranslucency", mask ?? Texture.White );
		}
		else if ( info.Alpha is not null && Packed( info.Alpha, Pack.Alpha ) is { } cutout )
		{
			// Hair, grates, foliage: alpha-tested, visible from both sides.
			material.SetFeature( "F_ALPHA_TEST", 1 );
			material.SetFeature( "F_RENDER_BACKFACES", 1 );
			material.Set( "g_tTranslucency", cutout );
			material.Set( "g_flAlphaTestReference", AlphaCutoff );
		}

		return material;
	}

	static Material NewMaterial( string folder, string stem )
	{
		var name = folder + (stem.Length > 0 ? stem : "default") + ".vmat";
		return Material.Create( name, "shaders/complex.shader", anonymous: false );
	}

	readonly object _flatLock = new();
	Texture _flatDefault, _flatGlass;

	/// <summary>Surface roughness used when a material has no specular map.</summary>
	const byte DefaultRoughness = 150;
	const byte GlassRoughness = 20;

	Texture FlatNormal( byte roughness )
	{
		lock ( _flatLock )
		{
			if ( roughness == GlassRoughness ) return _flatGlass ??= Solid( 128, 128, roughness, 255 );
			return _flatDefault ??= Solid( 128, 128, roughness, 255 );
		}
	}

	static Texture Solid( byte r, byte g, byte b, byte a )
		=> Texture.Create( 1, 1 ).WithData( new[] { r, g, b, a } ).WithStaticUsage().Finish();

	string ResolveTexture( string reference )
	{
		if ( string.IsNullOrWhiteSpace( reference ) ) return null;
		return _host.Resolve( reference )
			?? _host.Resolve( SomaMount.ChangeExtension( reference.Replace( '\\', '/' ), ".dds" ) );
	}

	Texture LoadTexture( string reference )
	{
		var path = ResolveTexture( reference );
		if ( path is null ) return null;

		return _textures.GetOrAdd( path, _ => new Lazy<Texture>( () =>
		{
			try
			{
				return TextureLoader.FromDds( _host.ReadBytes( path ) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"[SOMA] Texture {path}: {e.Message}" );
				return null;
			}
		} ) ).Value;
	}

	/// <summary>
	/// The complex shader's normal texture: the tangent-space normal hemi-octahedral encoded in R/G and roughness in B.
	/// HPL keeps the normal map (two-channel or RGB) and the specular map (gloss in alpha) separate.
	/// </summary>
	Texture NormalRoughness( string normalRef, string specRef, byte fallbackRoughness )
	{
		var normalPath = ResolveTexture( normalRef );
		var specPath = ResolveTexture( specRef );
		if ( normalPath is null && specPath is null ) return FlatNormal( fallbackRoughness );

		return _textures.GetOrAdd( $"{normalPath}|{specPath}|{fallbackRoughness}|nr", _ => new Lazy<Texture>( () =>
		{
			try
			{
				var normal = normalPath is null ? null : SomaDds.Decode( _host.ReadBytes( normalPath ) );
				var spec = specPath is null ? null : SomaDds.Decode( _host.ReadBytes( specPath ) );
				var w = normal?.Width ?? spec.Width;
				var h = normal?.Height ?? spec.Height;
				var data = new byte[w * h * 4];

				for ( int y = 0; y < h; y++ )
					for ( int x = 0; x < w; x++ )
					{
						var i = (y * w + x) * 4;

						float nx = 0, ny = 0, nz = 1;
						if ( normal is not null )
						{
							nx = normal.Data[i] / 127.5f - 1f;
							ny = normal.Data[i + 1] / 127.5f - 1f;
							if ( FlipNormalY ) ny = -ny;
							nz = MathF.Sqrt( MathF.Max( 0.0001f, 1f - nx * nx - ny * ny ) );
						}

						// Octahedral projection onto the hemisphere, rotated into the shader's diamond, 8-bit (128, 128) = +Z.
						var sum = MathF.Abs( nx ) + MathF.Abs( ny ) + nz;
						var dx = nx / sum;
						var dy = ny / sum;
						data[i] = ToByte( (dx + dy + 1.00392163f) * 0.5f );
						data[i + 1] = ToByte( (dx - dy + 1.00392163f) * 0.5f );

						// HPL specular maps carry gloss in alpha; roughness is its inverse.
						data[i + 2] = spec is null ? fallbackRoughness : (byte)(255 - SampleAlpha( spec, x / (float)w, y / (float)h ));
						data[i + 3] = 255;
					}

				var img = new SomaDds.Rgba { Width = w, Height = h, Data = data };
				var all = img.WithMips( out var mips );
				return Texture.Create( w, h ).WithData( all ).WithMips( mips ).WithStaticUsage().Finish();
			}
			catch ( Exception e )
			{
				Log.Warning( $"[SOMA] Normal map {normalPath ?? specPath}: {e.Message}" );
				return null;
			}
		} ) ).Value ?? FlatNormal( fallbackRoughness );
	}

	static byte ToByte( float v ) => (byte)Math.Clamp( MathF.Round( v * 255f ), 0f, 255f );

	/// <summary>Bilinear alpha, so a smaller specular map stretches over a bigger normal map smoothly.</summary>
	static float SampleAlpha( SomaDds.Rgba img, float u, float v )
	{
		var fx = u * img.Width - 0.5f; var fy = v * img.Height - 0.5f;
		var x0 = Math.Clamp( (int)MathF.Floor( fx ), 0, img.Width - 1 ); var y0 = Math.Clamp( (int)MathF.Floor( fy ), 0, img.Height - 1 );
		var x1 = Math.Min( x0 + 1, img.Width - 1 ); var y1 = Math.Min( y0 + 1, img.Height - 1 );
		var tx = Math.Clamp( fx - x0, 0f, 1f ); var ty = Math.Clamp( fy - y0, 0f, 1f );
		float A( int x, int y ) => img.Data[(y * img.Width + x) * 4 + 3];
		return (A( x0, y0 ) * (1 - tx) + A( x1, y0 ) * tx) * (1 - ty) + (A( x0, y1 ) * (1 - tx) + A( x1, y1 ) * tx) * ty;
	}

	/// <summary>A texture's alpha as a mask in every channel (translucency and alpha test read it).</summary>
	Texture Packed( string reference, Pack pack )
	{
		var path = ResolveTexture( reference );
		if ( path is null ) return null;

		return _textures.GetOrAdd( path + "|" + pack, _ => new Lazy<Texture>( () =>
		{
			try
			{
				var img = SomaDds.Decode( _host.ReadBytes( path ) );
				var d = img.Data;
				for ( int i = 0; i < d.Length; i += 4 ) d[i] = d[i + 1] = d[i + 2] = d[i + 3];

				var all = img.WithMips( out var mips );
				return Texture.Create( img.Width, img.Height ).WithData( all ).WithMips( mips ).WithStaticUsage().Finish();
			}
			catch ( Exception e )
			{
				Log.Warning( $"[SOMA] Texture {path}: {e.Message}" );
				return null;
			}
		} ) ).Value;
	}
}
