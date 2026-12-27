namespace Unity;

internal sealed class SoundLoader( ObjectRef asset ) : ResourceLoader<GameMount>
{
	protected override object Load() => AudioData.Load( Host.Data, asset, Path );
}
