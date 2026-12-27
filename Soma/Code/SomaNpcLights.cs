using System;

namespace Soma;

/// <summary>
/// The lights an entity carries in its .ent (Robothead's cyan eyes, the infected robot's head lamp), following the bones they
/// are attached to. Their strength follows <see cref="SomaEffects.Level"/>, the same value that drives the glow.
/// </summary>
public sealed class SomaNpcLights : Component
{
	/// <summary>Light colour is multiplied by this on top of the entity's own brightness. SOMA's NPC lights are faint.</summary>
	public static float LightGain = 3f;

	/// <summary>Point lights in the .ent have tiny radii (about 0.5 m); this widens them.</summary>
	public static float RadiusGain = 2f;

	sealed class Item
	{
		public SomaEntLight Def;
		public GameObject Object;
		public PointLight Point;
		public SpotLight Spot;
		public BoneCollection.Bone Bone;
	}

	/// <summary>
	/// The light definitions as text. NPCs are built as a prefab, which is serialized, and only properties survive that, so the
	/// lights themselves are created in <see cref="OnStart"/> from these. Format: kind|name|bone|r g b|brightness|radius|fov|shadows|rx ry rz
	/// </summary>
	[Property] public string[] Definitions { get; set; } = [];

	readonly List<Item> items = [];
	SkinnedModelRenderer renderer;
	SomaEffects effects;
	bool warned;

	// agent_infected_robot.hps: the head lamp fades with whether the player has been noticed.
	bool scripted;
	float spotBrightness = 0.25f;
	float flashMul = 3f;

	static string F( float v ) => v.ToString( System.Globalization.CultureInfo.InvariantCulture );
	static float P( string v ) => float.Parse( v, System.Globalization.CultureInfo.InvariantCulture );

	public void Setup( SomaEntity ent, SkinnedModelRenderer skinned )
	{
		Definitions = ent.Lights.Select( d => string.Join( "|", d.Kind, d.Name, d.Bone ?? "",
			$"{F( d.Color[0] )} {F( d.Color[1] )} {F( d.Color[2] )}", F( d.Brightness ), F( d.Radius ), F( d.Fov ), d.Shadows ? "1" : "0",
			$"{F( d.Rotation[0] )} {F( d.Rotation[1] )} {F( d.Rotation[2] )}" ) ).ToArray();
	}

	protected override void OnStart()
	{
		renderer = GetComponentsInChildren<SkinnedModelRenderer>( true ).FirstOrDefault();

		foreach ( var line in Definitions ?? [] )
		{
			var part = line.Split( '|' );
			if ( part.Length < 9 ) continue;

			var color = part[3].Split( ' ' ).Select( P ).ToArray();
			var rotation = part[8].Split( ' ' ).Select( P ).ToArray();
			var def = new SomaEntLight( part[0], part[1], part[2].Length > 0 ? part[2] : null, color, P( part[4] ), P( part[5] ), P( part[6] ), part[7] == "1", rotation );

			var go = new GameObject( GameObject, true, def.Name );
			var item = new Item { Def = def, Object = go };

			if ( def.Kind == "SpotLight" )
			{
				item.Spot = go.AddComponent<SpotLight>();
				item.Spot.ConeOuter = Math.Clamp( def.Fov * 90f / MathF.PI, 1f, 89f ); // full angle to half angle
				item.Spot.ConeInner = item.Spot.ConeOuter * 0.3f;
				item.Spot.Radius = def.Radius * SomaEntity.Metre;
				item.Spot.Shadows = def.Shadows;
			}
			else
			{
				item.Point = go.AddComponent<PointLight>();
				item.Point.Radius = def.Radius * SomaEntity.Metre * RadiusGain;
				item.Point.Shadows = false; // they sit inside the head
			}

			items.Add( item );
		}

		Log.Info( $"[SOMA] {GameObject.Name}: built {items.Count} lights, renderer {(renderer.IsValid() ? "found" : "MISSING")}" );
		if ( items.Count == 0 ) Log.Warning( $"[SOMA] {GameObject.Name}: no light definitions arrived" );
	}

	/// <summary>Switch the spotlight to the script's own fade (agent_infected_robot.hps OnUpdate).</summary>
	public void Notice( bool noticed, float delta )
	{
		scripted = true;
		spotBrightness = Approach( spotBrightness, noticed ? 3f * flashMul : 0.25f, delta * (noticed ? 3f : 0.2f) );
		flashMul = Approach( flashMul, noticed ? 1f : 3f, delta * (noticed ? 0.2f : 0.1f) );
	}

	protected override void OnUpdate()
	{
		if ( !renderer.IsValid() ) return;
		if ( !effects.IsValid() ) effects = SomaEffects.For( GameObject );

		var level = effects.Level;
		var shown = renderer.Enabled && renderer.GameObject.Enabled;
		var facing = renderer.GameObject.WorldRotation;

		foreach ( var item in items )
		{
			item.Object.Enabled = shown;
			if ( !shown ) continue;

			item.Bone ??= FindBone( item.Def.Bone );
			if ( item.Bone != null && renderer.TryGetBoneTransform( item.Bone, out var tx ) )
				item.Object.WorldPosition = tx.Position;
			else
			{
				item.Object.WorldPosition = WorldPosition + Vector3.Up * 60f;
				if ( !warned && item.Def.Bone != null ) { warned = true; Log.Warning( $"[SOMA] {GameObject.Name}: no bone '{item.Def.Bone}' for light {item.Def.Name}" ); }
			}

			var def = item.Def;
			var color = new Color( def.Color[0], def.Color[1], def.Color[2] );

			if ( item.Spot != null )
			{
				// Shines the way the character faces, tilted down as the .ent has it.
				item.Object.WorldRotation = facing * Rotation.FromPitch( -def.Rotation[0] * 180f / MathF.PI );
				var brightness = scripted ? spotBrightness : def.Brightness;
				item.Spot.LightColor = color * (brightness * LightGain * level);
			}
			else
			{
				item.Point.LightColor = color * (def.Brightness * LightGain * level);
			}
		}
	}

	BoneCollection.Bone FindBone( string name )
	{
		if ( name == null || renderer.Model?.Bones == null ) return null;

		var wanted = Normal( name );
		foreach ( var bone in renderer.Model.Bones.AllBones )
			if ( Normal( bone.Name ) == wanted ) return bone;
		return null;
	}

	/// <summary>"Bip001 Head", "Bip001_Head" and "bip001$head" all match.</summary>
	static string Normal( string name )
	{
		var chars = name.Where( char.IsLetterOrDigit ).ToArray();
		return new string( chars ).ToLowerInvariant();
	}

	static float Approach( float value, float goal, float step ) =>
		value < goal ? MathF.Min( value + step, goal ) : MathF.Max( value - step, goal );
}
