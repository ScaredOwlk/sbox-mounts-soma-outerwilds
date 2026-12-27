namespace Soma;

/// <summary>Loads a SOMA entity or static object as an s&amp;box Model.</summary>
sealed class SomaModelLoader( string source ) : ResourceLoader<SomaMount>
{
	protected override object Load() => Host.GetModel( source );
}

/// <summary>Builds a spawnable NPC prefab around a SOMA character model.</summary>
sealed class SomaNpcPrefabLoader( string source ) : ResourceLoader<SomaMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var ent = Host.GetEntity( source );
		if ( ent is null ) return null;

		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			SomaNpcFactory.Create( Host.GetModel( source ), ent );
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}
}
