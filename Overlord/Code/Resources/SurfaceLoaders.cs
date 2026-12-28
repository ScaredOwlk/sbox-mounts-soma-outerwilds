namespace OverlordMount;

internal sealed class TextureLoader( Asset asset ) : ResourceLoader<OverlordBaseMount>
{
	protected override object Load() => Host.LoadTexture( asset );
}

internal sealed class MaterialLoader( Asset asset ) : ResourceLoader<OverlordBaseMount>
{
	protected override object Load() => Host.LoadMaterial( asset );
}
