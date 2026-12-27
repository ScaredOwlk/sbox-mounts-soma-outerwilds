namespace Unity;

internal sealed class MaterialLoader( ObjectRef asset ) : ResourceLoader<GameMount>
{
	protected override object Load() => Host.CreateMaterial( Path, new( asset.Open(), asset.File.Fields ) );
}

/// <summary>Materials that use the shaders that come with Unity, drawn with the ones that come with the engine.</summary>
internal static class StandardMaterial
{
	static readonly string[] UnlitShaders = ["Unlit", "Particles", "GUI/", "UI/", "Sprites/", "TextMeshPro/", "LensFlare"];

	public static Material Create( GameMount mount, string path, MaterialData data )
	{
		var shader = mount.ShaderName( data.Shader );
		if ( shader == "Skybox/Cubemap" ) return CreateSky( mount, path, data );
		var material = Material.Create( path, "shaders/complex.shader" );
		bool unlit = UnlitShaders.Any( s => shader.Contains( s, StringComparison.OrdinalIgnoreCase ) );
		bool additive = shader.Contains( "Additive", StringComparison.OrdinalIgnoreCase ) || data.Float( "_DstBlend" ) == 1;
		bool translucent = additive || data.RenderQueue >= 3000 || shader.StartsWith( "Legacy Shaders/Particles" ) || shader.StartsWith( "Mobile/Particles" )
			|| data.Keywords.Overlaps( ["_SURFACE_TYPE_TRANSPARENT", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON"] );
		material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
		material.SetFeature( "F_ALPHA_TEST", !translucent && data.Keywords.Contains( "_ALPHATEST_ON" ) ? 1 : 0 );
		material.SetFeature( "F_RENDER_BACKFACES", unlit || data.Float( "_Cull", 2 ) == 0 || data.Float( "_CullMode", 2 ) == 0 ? 1 : 0 );

		var slot = data.Textures.ContainsKey( "_BaseMap" ) ? "_BaseMap" : "_MainTex";
		// A tinted material multiplies its diffuse map by a tint map of the same layout.
		var tintMap = data.Texture( "_TintMap" );
		bool tinted = data.Float( "_AlbedoTint" ) > 0 && !tintMap.IsNull;
		if ( tinted && mount.Blend( data.Texture( slot ), tintMap ) is { } blended ) material.Set( "g_tColor", blended );
		else material.SetTexture( mount, "g_tColor", data, slot );
		if ( data.Textures.TryGetValue( slot, out var texture ) )
		{
			material.Set( "g_vTexCoordScale", new Vector4( texture.Scale.x, texture.Scale.y, 1, 1 ) );
			material.Set( "g_vTexCoordOffset", new Vector4( texture.Offset.x, texture.Offset.y, 0, 0 ) );
		}
		var color = data.Color( "_BaseColor", data.Color( "_Color", Color.White ) );
		if ( (unlit || additive) && data.Colors.TryGetValue( "_TintColor", out var tint ) ) color = (tint * 2).WithAlpha( tint.a * 2 );
		material.Set( "g_vColorTint", color.ToLinear() );
		material.Set( "g_flAlphaTestReference", data.Float( "_Cutoff", 0.5f ) );
		SetMaps( mount, material, data );
		return material;
	}

	/// <summary>
	/// The normal, roughness, metalness, occlusion and emission. Every map is looked up by its real name, and what a material
	/// doesn't have is left neutral, with the occlusion white as the engine would otherwise draw a checkerboard.
	/// </summary>
	static void SetMaps( GameMount mount, Material material, MaterialData data )
	{
		var metallic = data.Texture( "_MetallicGlossMap" );
		// The Standard shader's specular setup has its smoothness in the same place, and no metalness.
		var gloss = metallic.IsNull ? data.Texture( "_SpecGlossMap" ) : metallic;
		bool taos = !gloss.IsNull && mount.TextureName( gloss ).EndsWith( "_taos", StringComparison.OrdinalIgnoreCase );

		if ( MapPacking.NormalRoughness( mount, data.Texture( "_BumpMap" ), gloss, data.Float( "_GlossMapScale", 1 ),
			data.Float( "_Glossiness", 0.5f ), data.Float( "_BumpScale", 1 ) ) is { } normal )
			material.Set( "g_tNormal", normal );
		material.Set( "g_flRoughnessScaleFactor", 1 );
		material.Set( "g_flMetalness", taos ? 0 : metallic.IsNull ? data.Float( "_Metallic" ) : MapPacking.Metalness( mount, metallic ) );

		// The occlusion is in the green channel, which for a taos map is where it is too.
		var occlusion = taos ? gloss : data.Texture( "_OcclusionMap" );
		material.Set( "g_tAmbientOcclusion", (occlusion.IsNull ? null : MapPacking.Channel( mount, occlusion, 1 )) ?? Texture.White );

		var emission = data.Texture( "_EmissionMap" );
		if ( !emission.IsNull && mount.LoadTexture( emission ) is { } glow )
		{
			var color = data.Color( "_EmissionColor", Color.White );
			material.SetFeature( "F_SELF_ILLUM", 1 );
			material.Set( "g_tSelfIllumMask", glow );
			material.Set( "g_flSelfIllumScale", Math.Max( color.r, Math.Max( color.g, color.b ) ) );
		}
	}

	static Material CreateSky( GameMount mount, string path, MaterialData data )
	{
		var material = Material.Create( path, "shaders/sky.shader" );
		if ( mount.LoadTexture( data.Texture( "_Tex" ) ) is not { } texture ) return material;
		material.Set( "g_tSkyTexture", texture );
		material.Set( "SkyTexture", texture );
		return material;
	}

	/// <summary>Returns whether the slot has a texture. Without one it's white, like in the game, as it would be black otherwise.</summary>
	public static bool SetTexture( this Material material, GameMount mount, string name, MaterialData data, string slot )
	{
		var texture = mount.LoadTexture( data.Texture( slot ) );
		material.Set( name, texture ?? Texture.White );
		return texture is not null;
	}

	/// <summary>Colours are stored as they look in the editor. Only those that can be brighter than white are linear.</summary>
	public static Vector4 ToLinear( this Color color )
	{
		static float Linear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );
		return new( Linear( color.r ), Linear( color.g ), Linear( color.b ), color.a );
	}
}
