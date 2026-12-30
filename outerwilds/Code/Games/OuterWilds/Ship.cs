using System.Numerics;

namespace Unity.OuterWilds;

/// <summary>What the ship is made of, read from the level it sits in.</summary>
internal static class ShipData
{
	public const string Name = "Ship_Body";
	const float Meter = Space.Scale;

	public readonly record struct Lamp( string Name, Transform Place, LightData Light );
	/// <summary>A thruster's flame, the way it pushes the ship, and how long its mesh is.</summary>
	public readonly record struct Flame( Transform Place, string Model, Vector3 Push, float Length, string Material );

	/// <summary>The parts it's drawn in. Those after the cabin come off when it blows up, apart from the suit.</summary>
	public static readonly string[] Pieces = ["cabin", "cockpit", "engine", "supplies", "gear_front", "gear_left", "gear_right", "suit", "hatch"];

	public static readonly Dictionary<string, string> Models = [];
	/// <summary>All of it at once, which is what the spawn menu measures.</summary>
	public static string Preview;
	/// <summary>Where the reactor is mended from.</summary>
	public static Vector3 Reactor;
	/// <summary>Collision for the whole ship, and for what is left of it.</summary>
	public static string Hull, Wreck;
	public static readonly List<Lamp> Lamps = [];
	public static readonly List<Flame> Flames = [];
	public static string Blast, BlastMaterial;
	public static float BlastSize;
	/// <summary>Each material with its baked light, and the same without it.</summary>
	public static readonly List<(string Lit, string Dark)> Baked = [];
	public static readonly Dictionary<ObjectRef, string> Materials = [];
	/// <summary>Where the pivot is, how the hatch is turned when shut, and which way it swings to open.</summary>
	public static Transform HatchShut;
	public static float HatchSwing = 180;
	public static Vector3 HatchCentre, HatchSize, Seat, Suit, Cabinet;
	public static readonly Dictionary<string, string> Sounds = [];

	/// <summary>Words that the clip for each cue has in its name, best first.</summary>
	static readonly (string Cue, string[][] Words)[] cues =
	[
		("buckle", [["cockpit", "buckleup"], ["buckle"]]), ("unbuckle", [["unbuckle"]]),
		("lightson", [["headlightson"], ["headlight", "on"]]), ("lightsoff", [["headlightsoff"], ["headlight", "off"]]),
		("ignition", [["thrustignition"], ["ship", "ignition"]]),
		("thrust", [["ship", "thrust", "translat"], ["ship", "thrust", "lp"], ["ship", "thrust"]]),
		("ambient", [["cabinambience"], ["cabin", "ambien"], ["ship", "ambien"]]),
		("alarm", [["masteralarm"], ["ship", "alarm"]]),
		("hatchopen", [["hatchopen"], ["hatch", "open"]]), ("hatchclose", [["hatchclose"], ["hatch", "close"]]),
		("impactlight", [["shipimpact", "nodamage"], ["ship", "impact"]]),
		("impactdamage", [["shipimpact", "lightdamage"], ["ship", "impact", "damage"], ["ship", "impact"]]),
		("impactheavy", [["shipimpact", "heavydamage"], ["ship", "impact", "heavy"], ["ship", "impact"]]),
		("explode", [["shipexplosion"], ["ship", "explo"]]),
		("suit", [["suitup"], ["suit", "on"]]), ("heal", [["medkit"], ["heal"]])
	];

	public static void Clear()
	{
		Models.Clear();
		(Hull, Wreck, Blast, BlastMaterial) = (null, null, null, null);
		Lamps.Clear();
		Flames.Clear();
		Baked.Clear();
		Materials.Clear();
		Sounds.Clear();
	}

	public static void FindSounds( GameMount mount )
	{
		var all = mount.SoundPaths.Select( p => (Path: p, Name: new string( System.IO.Path.GetFileNameWithoutExtension( p ).Where( char.IsLetterOrDigit ).Select( char.ToLowerInvariant ).ToArray() )) )
			.OrderBy( s => s.Name ).ToList();
		foreach ( var (cue, sets) in cues )
		{
			var path = sets.Select( words => all.FirstOrDefault( s => words.All( s.Name.Contains ) && (cue == "unbuckle" || !s.Name.Contains( "unbuckle" )) ).Path ).FirstOrDefault( p => p is not null );
			if ( path is not null ) Sounds[cue] = path;
			Log.Info( $"[ship] sound {cue}: {(path is null ? "none found" : System.IO.Path.GetFileNameWithoutExtension( path ))}" );
		}
	}

	/// <summary>Whether an object, or one between it and the root, has any of the words in its name.</summary>
	public static bool Under( SceneNode node, SceneNode root, params string[] words )
	{
		for ( ; node is not null && node.Object != root.Object; node = node.Parent )
			if ( words.Any( w => node.Name.Contains( w, StringComparison.OrdinalIgnoreCase ) ) ) return true;
		return false;
	}

	/// <summary>Every object under one that is switched on.</summary>
	public static IEnumerable<SceneNode> All( SceneNode node )
	{
		yield return node;
		foreach ( var child in node.Children )
			if ( child.IsActive )
				foreach ( var below in All( child ) ) yield return below;
	}

	public static IEnumerable<SceneNode> Everything( SceneNode node ) => node.Children.SelectMany( Everything ).Prepend( node );

	public static bool Drawn( SceneNode node, SceneNode root ) => !Under( node, root, "ShockLayer", "Shadowcaster", "DamageEffect", "DamageDecal", "DamageIndicator", "_Damaged",
		"Stencil", "ThrusterWash", "Effects_", "Explosion", "Proxy", "PlaneOffset", "BeamVolume", "Collision", "Colliders", "Volumes", "ShipDetector", "TractorBeam",
		"Canvas", "Minimap", "Marker", "LockOn", "Vignette", "Splash", "SpawnRoot", "ShipThrustIndicator" );

	public static bool Solid( SceneNode node, SceneNode root ) => !Under( node, root, "ExteriorOnly", "Hatch_Collision", "Volumes", "Trigger", "Effects_", "Repair", "ShipDetector" );

	/// <summary>Which of the pieces an object is part of.</summary>
	public static string Piece( SceneNode node, SceneNode root )
	{
		if ( Under( node, root, "HatchPivot" ) ) return "hatch";
		if ( Under( node, root, "PlayerSuit_Hanging", "ProbeLauncherChassis", "Props_HEA_Probe_STATIC" ) ) return "suit";
		if ( Under( node, root, "LandingGear_Front" ) ) return "gear_front";
		if ( Under( node, root, "LandingGear_Left" ) ) return "gear_left";
		if ( Under( node, root, "LandingGear_Right" ) ) return "gear_right";
		if ( Under( node, root, "Module_Cockpit" ) ) return "cockpit";
		if ( Under( node, root, "Module_Engine" ) ) return "engine";
		return Under( node, root, "Module_Supplies" ) ? "supplies" : "cabin";
	}

	static Vector3 BoxMiddle( Matrix4x4 place, MeshData mesh, out Vector3 size )
	{
		var box = BBox.FromPoints( mesh.Positions.Select( p => place.Transform( Space.Position( p ) ) ) );
		size = box.Size;
		return box.Center;
	}

	/// <summary>The mesh an object draws, whichever kind of renderer it has.</summary>
	public static ObjectRef MeshOf( GameMount mount, SceneNode node, RendererData renderer )
	{
		var source = renderer.SkinnedMesh;
		if ( renderer.Self.Class == ClassId.MeshRenderer && node.Component( ClassId.MeshFilter ) is { IsNull: false } filter )
		{
			var reader = filter.Open();
			reader.Reference();
			source = reader.Reference();
		}
		return mount.StreamedMesh( node ) is { IsNull: false } streamed ? streamed : source;
	}

	/// <summary>
	/// Each flame hangs under an object named for the way it pushes. The game keeps them at no size until they fire, so
	/// their place is read without the scale.
	/// </summary>
	static void FindFlames( GameMount mount, MountContext context, SceneNode root, Matrix4x4 scale )
	{
		(string Word, Vector3 Push)[] ways = [("Forward", Vector3.Forward), ("Backward", Vector3.Backward), ("Up", Vector3.Up), ("Down", Vector3.Down), ("Left", Vector3.Left), ("Right", Vector3.Right)];
		foreach ( var node in Everything( root ) )
		{
			if ( !node.Name.Contains( "ThrusterFlame", StringComparison.OrdinalIgnoreCase ) || node.Parent is not { } thruster ) continue;
			var way = ways.FirstOrDefault( w => thruster.Name.StartsWith( w.Word, StringComparison.OrdinalIgnoreCase ) );
			var part = EntityPartLoader.Renderers( node ).FirstOrDefault();
			if ( way.Word is null || part is null || part.Materials.Length == 0 ) continue;
			var asset = MeshOf( mount, node, part );
			if ( asset.IsNull ) continue;

			var reader = node.Component( ClassId.Transform ).Open();
			reader.Skip( 12 ); // owner
			var rotation = Space.Rotate( reader.Quaternion() );
			var position = Space.Position( reader.Vector3() );
			(thruster.RelativeTo( root ) * scale).TryDecompose( out var parent );
			var place = new Transform( parent.Position, parent.Rotation ).ToWorld( new Transform( position, rotation ) );
			var box = BBox.FromPoints( new MeshData( mount.Data, asset ).Positions.Select( p => Space.Position( p ) ) );

			var model = new EntityPartLoader( node.Object );
			context.Add( ResourceType.Model, $"entities/ship/flame_{Flames.Count}.vmdl", model );
			var glow = new FlameMaterialLoader( part.Materials[0] );
			context.Add( ResourceType.Material, $"entities/ship/flame_{Flames.Count}.vmat", glow );
			Flames.Add( new( place, model.Path, way.Push, Math.Max( box.Size.x, Math.Max( box.Size.y, box.Size.z ) ), glow.Path ) );
		}
		Log.Info( $"[ship] {Flames.Count} thruster flames" );
	}

	public static void Register( GameMount mount, MountContext context, ObjectRef obj )
	{
		var root = SceneNode.Read( obj );
		var nodes = All( root ).ToList();
		var size = ModelSource.ScaleOf( root );
		var scale = Matrix4x4.CreateScale( size.x, size.y, size.z );
		Transform Place( SceneNode node )
		{
			(node.RelativeTo( root ) * scale).TryDecompose( out var t );
			return new( t.Position, t.Rotation );
		}
		Vector3 PointOf( string name, Vector3 otherwise ) => Everything( root ).FirstOrDefault( n => n.Name == name ) is { } found ? Place( found ).Position : otherwise;

		FindFlames( mount, context, root, scale );

		// Every lamp the ship has. The level leaves most of them switched off until there's power.
		foreach ( var node in Everything( root ) )
		{
			if ( node.Component( ClassId.Light ) is not { IsNull: false } component
				|| Under( node, root, "Damage", "Indicator", "Alarm", "TractorBeam", "Effects_", "ShipThrustIndicator", "Minimap", "Marker", "Canvas", "Splash", "ThrusterFlame", "Reactor" ) ) continue;
			var light = LightData.Read( component );
			if ( light.Intensity > 0 && light.Range > 0 ) Lamps.Add( new( node.Name, Place( node ), light ) );
		}

		Seat = PointOf( "CockpitAttachPoint", Vector3.Up * Meter );
		Reactor = PointOf( "ReactorComponent", Seat );
		Suit = PointOf( "PlayerSuit_Jacket", default );
		Cabinet = PointOf( "PlayerRecoveryPoint", Suit );

		// The ship's materials are made again, for its glass and its baked maps.
		int made = 0;
		foreach ( var node in Everything( root ) )
			foreach ( var renderer in EntityPartLoader.Renderers( node ) )
				foreach ( var material in renderer.Materials )
				{
					if ( material.IsNull || Materials.ContainsKey( material ) ) continue;
					var lit = new ShipMaterialLoader( material, true );
					context.Add( ResourceType.Material, $"entities/ship/material_{made}.vmat", lit );
					var dark = new ShipMaterialLoader( material, false );
					context.Add( ResourceType.Material, $"entities/ship/material_{made}_dark.vmat", dark );
					Materials[material] = lit.Path;
					Baked.Add( (lit.Path, dark.Path) );
					made++;
				}

		var pivot = nodes.FirstOrDefault( n => n.Name == "HatchPivot" );
		foreach ( var piece in Pieces )
		{
			// The hatch turns, so it's made in the space of its pivot.
			var from = piece == "hatch" ? pivot : root;
			if ( from is null ) continue;
			var loader = new ShipModelLoader( obj, piece, piece != "suit" && piece != "hatch" );
			context.Add( ResourceType.Model, $"entities/ship/{piece}.vmdl", loader );
			Models[piece] = loader.Path;
		}
		var all = new ShipModelLoader( obj, "all", false );
		context.Add( ResourceType.Model, "entities/ship/preview.vmdl", all );
		Preview = all.Path;
		var hull = new ShipModelLoader( obj, null, true );
		context.Add( ResourceType.Model, "entities/ship/hull.vmdl", hull );
		Hull = hull.Path;
		Wreck = Models["cabin"];

		if ( Everything( root ).FirstOrDefault( n => n.Name == "Explosion_Ship" ) is { } blast && EntityPartLoader.Renderers( blast ).FirstOrDefault() is { Materials.Length: > 0 } fire )
		{
			var model = new EntityPartLoader( blast.Object );
			context.Add( ResourceType.Model, "entities/ship/blast.vmdl", model );
			var glow = new FlameMaterialLoader( fire.Materials[0] );
			context.Add( ResourceType.Material, "entities/ship/blast.vmat", glow );
			(Blast, BlastMaterial) = (model.Path, glow.Path);
			var asset = MeshOf( mount, blast, fire );
			var box = asset.IsNull ? default : BBox.FromPoints( new MeshData( mount.Data, asset ).Positions.Select( p => Space.Position( p ) ) );
			BlastSize = Math.Max( box.Size.Length, 1 );
		}

		var shut = nodes.FirstOrDefault( n => n.Name == "Hatch_Collision_Closed" );
		if ( pivot is not null )
		{
			HatchShut = Place( pivot );
			(HatchSwing, HatchCentre, HatchSize) = (180, HatchShut.Position, new( 2 * Meter, 2 * Meter, Meter / 4 ));
		}
		var meshPart = shut?.Component( ClassId.MeshCollider ) is { IsNull: false } collider && new ColliderData( collider ) is { Mesh.IsNull: false } shape
			? new MeshData( mount.Data, shape.Mesh ) : null;
		if ( pivot is not null && meshPart is not null )
		{
			HatchCentre = BoxMiddle( shut.RelativeTo( root ) * scale, meshPart, out HatchSize );
			// The hatch's own mesh says whether the level has it open or shut: the pivot turns half way round between them.
			var leaf = All( pivot ).SelectMany( n => ModelSource.PartsOf( mount, n ).Select( p => (Node: n, p.Mesh) ) ).FirstOrDefault();
			if ( leaf.Node is not null )
			{
				var local = BoxMiddle( leaf.Node.RelativeTo( pivot ) * scale, new MeshData( mount.Data, leaf.Mesh ), out _ );
				var turned = Rotation.FromAxis( Vector3.Left, 180 );
				if ( (HatchShut.PointToWorld( turned * local ) - HatchCentre).Length < (HatchShut.PointToWorld( local ) - HatchCentre).Length )
					HatchShut = new( HatchShut.Position, HatchShut.Rotation * turned );
				// Down and out, not up through the floor.
				var half = HatchShut.Rotation * Rotation.FromAxis( Vector3.Left, 90 );
				HatchSwing = (HatchShut.Position + half * local).z < HatchCentre.z ? 180 : -180;
			}
		}

		var prefab = new ShipPrefab();
		prefab.Tags.Add( "item" );
		context.Add( ResourceType.PrefabFile, "entities/items/ship", prefab );
		Log.Info( $"[ship] read {nodes.Count} objects, {Lamps.Count} lights" );
	}
}

/// <summary>
/// Meshes and collision under an object as one model. For the ship it takes one of its pieces, or with no piece the
/// collision of the whole of it.
/// </summary>
internal sealed class ShipModelLoader( ObjectRef obj, string piece, bool solid, bool ship = true ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var root = SceneNode.Read( obj );
		var origin = piece == "hatch" ? ShipData.All( root ).First( n => n.Name == "HatchPivot" ) : root;
		var size = ModelSource.ScaleOf( origin );
		var scale = Matrix4x4.CreateScale( size.x, size.y, size.z );
		var meshes = new Dictionary<ObjectRef, MeshData>();
		MeshData Read( ObjectRef asset ) => meshes.TryGetValue( asset, out var mesh ) ? mesh : meshes[asset] = new( Host.Data, asset );
		if ( !Matrix4x4.Invert( origin.World, out var inverse ) ) inverse = Matrix4x4.Identity;

		var surfaces = new Dictionary<ObjectRef, (List<BakedVertex> Vertices, List<int> Indices)>();
		var builder = Model.Builder.WithName( Path );
		var body = solid ? builder.AddBody( piece is null || piece == "cabin" ? 3000 : 300, Surface.FindByName( "metal" ) ) : null;
		var points = new List<Vector3>();
		var lower = ModelSource.LowerLods( root );
		int shapes = 0;
		foreach ( var node in ShipData.All( root ) )
		{
			if ( ship && piece is not (null or "all") && ShipData.Piece( node, root ) != piece ) continue;
			var matrix = node.RelativeTo( origin ) * scale;
			if ( piece is not null && ShipData.Drawn( node, root ) )
			{
				foreach ( var renderer in EntityPartLoader.Renderers( node ) )
				{
					var source = ShipData.MeshOf( Host, node, renderer );
					if ( source.IsNull || source.Class != ClassId.Mesh || lower.Contains( renderer.Self ) ) continue;
					var data = Read( source );
					// A level bakes its still objects into shared meshes, in the space of the batch.
					var place = matrix;
					if ( renderer.IsBatched )
						place = (renderer.BatchRoot.IsNull ? Matrix4x4.Identity : SceneNode.Read( renderer.BatchRoot.Open().Reference() ).World) * inverse * scale;
					int count = renderer.IsBatched ? renderer.SubMeshCount : data.SubMeshes.Length;
					for ( int i = 0; i < Math.Min( renderer.Materials.Length, count ); i++ )
					{
						var part = data.SubMeshes[renderer.FirstSubMesh + i];
						var placed = Geometry.Vertices( data, part, place );
						if ( placed.Length == 0 ) continue;
						// Screen effects and map icons are far bigger or further out than any part of a ship.
						var box = BBox.FromPoints( placed.Select( v => v.Position ) );
						float largest = Math.Max( box.Size.x, Math.Max( box.Size.y, box.Size.z ) );
						if ( largest > (ship ? 16 : 60) * Space.Scale || box.Center.Length > (ship ? 10 : 60) * Space.Scale ) continue;
						if ( !surfaces.TryGetValue( renderer.Materials[i], out var surface ) ) surfaces[renderer.Materials[i]] = surface = ([], []);
						int first = surface.Vertices.Count;
						for ( int v = 0; v < placed.Length; v++ )
							surface.Vertices.Add( new()
							{
								Position = placed[v].Position,
								Normal = placed[v].Normal,
								Tangent = placed[v].Tangent,
								TexCoord = placed[v].TexCoord,
								Color = placed[v].Color,
								TexCoord2 = data.TexCoords2 is { } second ? second[part.FirstVertex + v] : placed[v].TexCoord
							} );
						surface.Indices.AddRange( Geometry.Indices( data, part, place ).Select( n => n + first ) );
						points.Add( box.Mins );
						points.Add( box.Maxs );
					}
				}
			}

			if ( body is null || !ShipData.Solid( node, root ) ) continue;
			foreach ( var component in node.Components )
				if ( ColliderData.Is( component.Class ) && new ColliderData( component ) is { IsSolid: true } shape )
				{
					Geometry.AddShape( body, shape.Mesh.IsNull ? null : Read( shape.Mesh ), shape, matrix, true );
					shapes++;
				}
		}

		// Something with no collision of its own is a box around what's seen.
		if ( body is not null && shapes == 0 && points.Count > 0 )
		{
			var all = BBox.FromPoints( points );
			body.AddBox( all.Size / 2, new Transform( all.Center ) );
		}

		foreach ( var (material, (vertices, indices)) in surfaces )
		{
			if ( indices.Count == 0 ) continue;
			var look = ShipData.Materials.TryGetValue( material, out var made ) ? Material.Load( made ) : Host.LoadMaterial( material );
			var mesh = new Mesh( look ) { Bounds = BBox.FromPoints( vertices.Select( v => v.Position ) ) };
			mesh.CreateVertexBuffer( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			builder.AddMesh( mesh );
		}
		return builder.Create();
	}
}

/// <summary>
/// A material of the ship's. The cockpit's gold glass is solid and seen through from behind only, other glass is clear, and
/// the whole-ship maps are read from the second texture coordinates.
/// </summary>
internal sealed class ShipMaterialLoader( ObjectRef asset, bool powered ) : ResourceLoader<GameMount>
{
	/// <summary>The colours of the three groups of lamps that the lightmap's red, green and blue hold.</summary>
	static readonly Vector3 Red = new( 1, 0.82f, 0.6f ), Green = new( 1, 0.62f, 0.35f ), Blue = new( 0.5f, 0.7f, 1 );

	protected override object Load()
	{
		var name = asset.Name;
		bool gold = name.Contains( "GoldGlass", StringComparison.OrdinalIgnoreCase );
		if ( !gold && name.Contains( "Glass", StringComparison.OrdinalIgnoreCase ) && !name.Contains( "Decal", StringComparison.OrdinalIgnoreCase )
			&& Material.Load( "materials/sbox/glass/glass_a.vmat" ) is { } glass )
			return glass;

		var data = new MaterialData( asset.Open(), asset.File.Fields );
		var material = StandardMaterial.Create( Host, Path, data );
		if ( gold )
		{
			material.SetFeature( "F_TRANSLUCENT", 0 );
			material.SetFeature( "F_ALPHA_TEST", 0 );
			material.SetFeature( "F_RENDER_BACKFACES", 0 );
		}

		var slots = data.Textures.Values.Select( t => t.Texture ).Where( t => !t.IsNull ).Select( t => (Texture: t, Name: Host.TextureName( t )) )
			.Where( t => t.Name.StartsWith( "Ship", StringComparison.OrdinalIgnoreCase ) ).ToList();
		var baked = slots.FirstOrDefault( t => t.Name.EndsWith( "_AO", StringComparison.OrdinalIgnoreCase ) );
		if ( baked.Texture.IsNull || MapPacking.Channel( Host, baked.Texture, 1 ) is not { } occlusion ) return material;
		material.SetFeature( "F_SECONDARY_UV", 1 );
		material.Set( "g_bUseSecondaryUvForAmbientOcclusion", 1 );
		material.Set( "g_tAmbientOcclusion", occlusion );

		if ( !powered || !baked.Name.StartsWith( "ShipInterior", StringComparison.OrdinalIgnoreCase ) ) return material;
		var map = slots.FirstOrDefault( t => t.Name.Contains( "Lightmap", StringComparison.OrdinalIgnoreCase ) ).Texture;
		if ( map.IsNull ) map = Host.TextureNamed( "ShipInterior_HEA_Lightmap_4k" );
		if ( map.IsNull || Lightmap( map ) is not { } light ) return material;
		material.SetFeature( "F_SELF_ILLUM", 1 );
		material.Set( "g_tSelfIllumMask", light );
		material.Set( "g_bUseSecondaryUvForSelfIllum", 1 );
		material.Set( "g_flSelfIllumAlbedoFactor", 1 );
		material.Set( "g_vSelfIllumTint", new Vector4( 1, 1, 1, 1 ) );
		material.Set( "g_flSelfIllumScale", 1 );
		return material;
	}

	/// <summary>The three channels, each given its colour and added up, at half the size.</summary>
	Texture Lightmap( ObjectRef source ) => Host.Derived( "lightmap", source, 0, 0, ( game, map ) =>
	{
		if ( !Pixels.Decode( game, map, out int width, out int height, out var rgba, out var format ) )
		{
			Log.Warning( $"[ship] can't decode the lightmap, which is {format}" );
			return null;
		}
		int w = width / 2, h = height / 2;
		var result = new byte[w * h * 4];
		for ( int y = 0; y < h; y++ )
		{
			for ( int x = 0; x < w; x++ )
			{
				int from = (y * 2 * width + x * 2) * 4, to = (y * w + x) * 4;
				var color = Red * rgba[from] + Green * rgba[from + 1] + Blue * rgba[from + 2];
				result[to] = (byte)Math.Min( color.x, 255 );
				result[to + 1] = (byte)Math.Min( color.y, 255 );
				result[to + 2] = (byte)Math.Min( color.z, 255 );
				result[to + 3] = 255;
			}
		}
		return Pixels.Create( "unity/ship/lightmap", w, h, result );
	} );
}

/// <summary>A thruster flame or blast: see-through and lit from itself.</summary>
internal sealed class FlameMaterialLoader( ObjectRef asset ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var material = StandardMaterial.Create( Host, Path, new( asset.Open(), asset.File.Fields ) );
		material.SetFeature( "F_TRANSLUCENT", 1 );
		material.SetFeature( "F_ALPHA_TEST", 0 );
		material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.SetFeature( "F_SELF_ILLUM", 1 );
		material.Set( "g_vColorTint", new Vector4( 1, 0.55f, 0.2f, 0.55f ) );
		material.Set( "g_tSelfIllumMask", Texture.White );
		material.Set( "g_vSelfIllumTint", new Vector4( 1, 0.5f, 0.15f, 1 ) );
		material.Set( "g_flSelfIllumScale", 4 );
		return material;
	}
}

/// <summary>
/// The ship. Use the seat to fly it, walk under it to be drawn up through the hatch, and use the hatch from inside to get out.
/// Use the hanging suit to put it on and the cabinet by it to heal. Holding use on a damaged ship repairs it, and a bad
/// enough crash blows it apart.
/// </summary>
[Title( "Ship" )]
public sealed class Ship : Craft, Component.IPressable
{
	const float HullRepairTime = 5, PartRepairTime = 3;
	/// <summary>Seconds from the reactor being damaged to the ship blowing up.</summary>
	const float ReactorTime = 30;
	/// <summary>
	/// The speeds of a knock, in meters a second, that hurt the hull, wreck a side outright, and blow the ship up. The game's
	/// are 30, 200 and 300, which can't be reached here.
	/// </summary>
	const float HurtSpeed = 20, WreckSpeed = 130, DoomSpeed = 90;

	public enum Part { LeftThruster = 1, RightThruster = 2, Headlights = 4, FuelTank = 8, Electrical = 16, Engine = 32 }
	static readonly string[] sides = ["front", "back", "left", "right", "top", "bottom"];

	[Sync( SyncFlags.FromHost )] public bool HatchOpen { get; set; }
	[Sync( SyncFlags.FromHost )] public bool LightsOn { get; set; }
	[Sync( SyncFlags.FromHost )] public int Broken { get; set; }
	[Sync( SyncFlags.FromHost )] public int Breached { get; set; }
	[Sync( SyncFlags.FromHost )] public float Fuel { get; set; } = 1;
	[Sync( SyncFlags.FromHost )] public bool Destroyed { get; set; }
	/// <summary>A module has come off, which leaves it without power or thrust.</summary>
	[Sync( SyncFlags.FromHost )] public bool Failed { get; set; }
	/// <summary>Seconds until the reactor goes, or nothing while it's sound.</summary>
	[Sync( SyncFlags.FromHost )] public float Countdown { get; set; }
	/// <summary>The sides whose modules have come off.</summary>
	[Sync( SyncFlags.FromHost )] public int Detached { get; set; }
	[Sync( SyncFlags.FromHost )] public bool SuitTaken { get; set; }

	/// <summary>How much brighter than the game's figures the lamps are.</summary>
	[Property] public float LampStrength { get; set; } = 1.5f;

	// Host only.
	readonly float[] integrity = [1, 1, 1, 1, 1, 1];
	readonly Dictionary<Part, float> repair = [];

	// Everywhere.
	readonly Dictionary<string, ModelRenderer> pieces = [];
	readonly List<(ShipData.Lamp Lamp, Light Light)> lamps = [];
	readonly List<(ShipData.Flame Flame, GameObject Object)> flames = [];
	readonly List<float> burn = [];
	readonly List<GameObject> debris = [];
	GameObject hatchBlock, beam, blast;
	PointLight warning;
	float swing;
	bool wasOpen, wasOn, built, dark;
	readonly HashSet<string> thrown = [];
	SoundHandle ambient, thruster, alarm;
	TimeSince flicker = 10, sinceBlast = 10;
	string message;
	TimeUntil messageEnds;

	// The beam's pull on whoever is at this machine.
	PlayerController lifted;
	Vector3 liftedFrom;
	TimeSince liftedFor;
	bool liftMotion, liftColliders, dropped;

	protected override Vector3 EyePoint => ShipData.Seat + Vector3.Up * 0.85f * Meter;
	protected override bool CanFly => !Destroyed && !Failed;

	Vector3 HatchPoint => WorldTransform.PointToWorld( ShipData.HatchCentre );
	bool Has( Part part ) => (Broken & (int)part) != 0;
	bool Damaged => Broken != 0 || Breached != 0;

	static Model Loaded( string path ) => path is not null && Model.Load( path ) is { IsError: false } model ? model : null;

	bool Build()
	{
		if ( built ) return true;
		if ( Loaded( ShipData.Hull ) is not { } hull ) return false;
		built = true;

		pieces.Clear();
		foreach ( var (piece, path) in ShipData.Models )
		{
			if ( Loaded( path ) is not { } model ) continue;
			var go = Child( GameObject, piece );
			if ( piece == "hatch" ) go.LocalTransform = ShipData.HatchShut;
			pieces[piece] = go.AddComponent<ModelRenderer>();
			pieces[piece].Model = model;
		}
		// The hull model is only collision, so the size comes from what's drawn.
		Size = pieces.Where( p => p.Key != "hatch" ).Select( p => p.Value.Model.Bounds ).Aggregate( ( a, b ) => a.AddBBox( b ) );

		hatchBlock = Child( GameObject, "Hatch block" );
		hatchBlock.LocalPosition = ShipData.HatchCentre;
		hatchBlock.AddComponent<BoxCollider>().Scale = ShipData.HatchSize;

		beam = Child( GameObject, "Tractor beam" );
		beam.LocalPosition = ShipData.HatchCentre + Vector3.Down * 1.5f * Meter;
		Glow( beam, new Color( 0.3f, 0.7f, 0.5f ) * 2, 5 );

		var warn = Child( GameObject, "Warning light" );
		warn.LocalPosition = ShipData.Seat + Vector3.Up * 1.2f * Meter;
		warning = Glow( warn, new Color( 1, 0.05f, 0.02f ) * 3, 7 );

		flames.Clear();
		burn.Clear();
		foreach ( var flame in ShipData.Flames )
		{
			if ( Loaded( flame.Model ) is not { } shape ) continue;
			var go = Child( GameObject, "Flame" );
			go.LocalPosition = flame.Place.Position;
			go.LocalRotation = flame.Place.Rotation;
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = shape;
			renderer.MaterialOverride = Material.Load( flame.Material );
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			Glow( go, new Color( 1, 0.45f, 0.15f ) * 2, 4 );
			go.Enabled = false;
			flames.Add( (flame, go) );
			burn.Add( 0 );
		}

		lamps.Clear();
		foreach ( var lamp in ShipData.Lamps )
		{
			var go = Child( GameObject, lamp.Name );
			go.LocalTransform = lamp.Place;
			Light light;
			if ( lamp.Light.Type == LightData.Spot )
			{
				var spot = go.AddComponent<SpotLight>();
				spot.Radius = lamp.Light.Range * Meter;
				spot.Attenuation = 10000 / (Meter * Meter);
				spot.ConeOuter = lamp.Light.SpotAngle / 2;
				spot.ConeInner = lamp.Light.InnerSpotAngle / 2;
				light = spot;
			}
			else
			{
				var point = go.AddComponent<PointLight>();
				point.Radius = lamp.Light.Range * Meter;
				point.Attenuation = 10000 / (Meter * Meter);
				light = point;
			}
			// Unity's colours are as they look, and its intensity multiplies the linear light.
			var linear = lamp.Light.Color.ToLinear();
			light.LightColor = new Color( linear.x, linear.y, linear.z ) * lamp.Light.Intensity * LampStrength;
			light.Shadows = false;
			lamps.Add( (lamp, light) );
		}
		return true;
	}

	static PointLight Glow( GameObject go, Color color, float meters )
	{
		var light = go.AddComponent<PointLight>();
		light.LightColor = color;
		light.Radius = meters * Meter;
		light.Attenuation = 10000 / (Meter * Meter);
		light.Shadows = false;
		return light;
	}

	/// <summary>Swaps the interior's materials for ones without their baked light, or back.</summary>
	void Darken( bool off )
	{
		if ( dark == off ) return;
		dark = off;
		var swaps = ShipData.Baked.Select( b => (Lit: Material.Load( b.Lit ), b.Dark) ).ToList();
		foreach ( var renderer in pieces.Values )
		{
			if ( !renderer.IsValid() ) continue;
			for ( int i = 0; i < renderer.Materials.Count; i++ )
			{
				var original = renderer.Materials.GetOriginal( i );
				var swap = swaps.FirstOrDefault( s => s.Lit == original );
				if ( swap.Lit is not null ) renderer.Materials.SetOverride( i, off ? Material.Load( swap.Dark ) : null );
			}
		}
	}

	protected override void OnUpdate()
	{
		if ( !Build() ) return;
		Shed();
		if ( Chair is { } chair && chair.IsValid() ) chair.Enabled = !Destroyed;

		if ( HatchOpen != wasOpen ) Play( HatchOpen ? "hatchopen" : "hatchclose" );
		if ( LightsOn != wasOn ) Play( LightsOn ? "lightson" : "lightsoff" );
		(wasOpen, wasOn) = (HatchOpen, LightsOn);

		swing = MathX.Approach( swing, HatchOpen ? 1 : 0, Time.Delta / 0.6f );
		if ( pieces.TryGetValue( "hatch", out var hatch ) )
			hatch.GameObject.LocalRotation = ShipData.HatchShut.Rotation * Rotation.FromAxis( Vector3.Left, ShipData.HatchSwing * swing );
		hatchBlock.Enabled = !HatchOpen;
		beam.Enabled = HatchOpen && !Pilot.IsValid() && !Destroyed;
		if ( pieces.TryGetValue( "suit", out var suit ) ) suit.Enabled = !SuitTaken && !Destroyed;

		bool power = !Destroyed && !Failed && !Has( Part.Electrical ) && flicker > 1;
		foreach ( var (lamp, light) in lamps )
		{
			bool headlight = lamp.Name.Contains( "Headlights" ) || lamp.Name.Contains( "Landinglight" );
			light.Enabled = power && (!headlight || LightsOn && !Has( Part.Headlights ));
		}
		Darken( !power );

		bool critical = !Destroyed && Countdown > 0;
		Loop( ref ambient, "ambient", !Destroyed && !Has( Part.Electrical ), 0.6f );
		Loop( ref thruster, "thrust", Pushing.Length > 0.1f );
		// The master alarm means it's about to blow up, and it's for all to hear.
		Loop( ref alarm, "alarm", critical );
		warning.Enabled = critical && Time.Now % 1 < 0.5f;
		if ( critical && Local() is { } near && near.WorldPosition.Distance( Middle ) < 12 * Meter )
			DebugOverlay.ScreenText( new Vector2( Screen.Width / 2, Screen.Height * 0.25f ), $"REACTOR CRITICAL {Countdown:0}", 24 );

		for ( int i = 0; i < flames.Count; i++ )
		{
			var (flame, go) = flames[i];
			burn[i] = MathX.Approach( burn[i], Math.Clamp( Vector3.Dot( Pushing, flame.Push ), 0, 1 ), Time.Delta * 5 );
			go.Enabled = burn[i] > 0.02f;
			// Three meters long at full thrust, whatever size the mesh was made.
			if ( go.Enabled ) go.LocalScale = 3 * Meter / Math.Max( flame.Length, 1 ) * burn[i] * Game.Random.Float( 0.9f, 1.1f );
		}

		if ( blast.IsValid() )
		{
			// Out to 25 meters across in half a second, and gone soon after.
			blast.LocalScale = 25 * Meter / ShipData.BlastSize * Math.Min( sinceBlast / 0.5f, 1 );
			if ( sinceBlast > 1.1f ) blast.Destroy();
		}

		Controls();
		if ( !Seated.IsValid() ) OnFoot();
		if ( message is not null && !messageEnds ) DebugOverlay.ScreenText( new Vector2( Screen.Width / 2, Screen.Height * 0.7f ), message, 18 );
	}

	protected override string Readout()
	{
		var broken = Enum.GetValues<Part>().Where( Has ).Select( p => p.ToString() )
			.Concat( sides.Where( ( _, i ) => (Breached & 1 << i) != 0 ).Select( s => $"{s} hull" ) ).ToArray();
		return $"Fuel {Fuel * 100:0}%" + (broken.Length > 0 ? $"   DAMAGED: {string.Join( ", ", broken )}" : "");
	}

	protected override Vector3 Limit( Vector3 wish )
	{
		if ( Fuel <= 0 || Has( Part.LeftThruster ) && Has( Part.RightThruster ) ) return default;
		// With one bank gone it can only push toward the other side, and weakly otherwise.
		if ( Has( Part.LeftThruster ) ) wish = new( wish.x / 2, Math.Min( wish.y, 0 ), wish.z / 2 );
		if ( Has( Part.RightThruster ) ) wish = new( wish.x / 2, Math.Max( wish.y, 0 ), wish.z / 2 );
		return Has( Part.Engine ) ? wish * 0.6f : wish;
	}

	protected override void Flown( float amount ) => Fuel = Math.Max( Fuel - amount * 0.0002f, 0 );
	protected override void Boarded() => HatchOpen = false;

	protected override void OnFixedUpdate()
	{
		if ( Networking.IsHost && !Destroyed && Has( Part.FuelTank ) ) Fuel = Math.Max( Fuel - 0.005f * Time.Delta, 0 );
		if ( Networking.IsHost && !Destroyed && Countdown > 0 )
		{
			Countdown = Math.Max( Countdown - Time.Delta, 0 );
			if ( Countdown <= 0 ) Explode();
		}
		if ( !Seated.IsValid() && Local() is { } player && Damaged && !Destroyed && Input.Down( "use" ) )
		{
			// The reactor is mended from inside, and the rest from wherever it's looked at.
			var reactor = WorldTransform.PointToWorld( ShipData.Reactor );
			if ( Has( Part.Engine ) && player.EyePosition.Distance( reactor ) < 3 * Meter && Miss( player, reactor ) < 1.5f * Meter ) Mend( player.GameObject, Time.Delta );
			else if ( Aim( player, 3 * Meter ) is { } hit ) Repair( hit, Time.Delta );
		}
		base.OnFixedUpdate();
	}

	/// <summary>The hatch and its beam, for the player at this machine when they are on foot.</summary>
	void OnFoot()
	{
		if ( lifted.IsValid() )
		{
			Lift();
			return;
		}
		if ( Destroyed || Pilot.IsValid() || Local() is not { } player || !player.UseInputControls ) return;
		var offset = player.WorldPosition - HatchPoint;
		float up = Vector3.Dot( offset, WorldRotation.Up );
		float across = (offset - WorldRotation.Up * up).Length;
		if ( across > 1.6f * Meter || up < -8 * Meter ) dropped = false;
		if ( dropped || across > 1.3f * Meter || up > -0.5f * Meter || up < -8 * Meter || WorldRotation.Up.z < 0.7f || !player.Body.IsValid() ) return;

		// The beam takes hold and carries them right through.
		lifted = player;
		(liftedFor, liftedFrom) = (0, WorldTransform.PointToLocal( player.WorldPosition ));
		liftMotion = player.Body.MotionEnabled;
		player.Body.MotionEnabled = false;
		if ( player.ColliderObject.IsValid() )
		{
			liftColliders = player.ColliderObject.Enabled;
			player.ColliderObject.Enabled = false;
		}
		SetHatch( true, player.GameObject );
	}

	/// <summary>Up under the hatch, through it, then off to the side of it on to the floor.</summary>
	void Lift()
	{
		var inward = (ShipData.Seat - ShipData.HatchCentre).WithZ( 0 ).Normal;
		var under = ShipData.HatchCentre + Vector3.Down * 1.2f * Meter;
		var over = ShipData.HatchCentre + Vector3.Up * 0.5f * Meter;
		var floor = over + inward * 1.6f * Meter;
		float t = liftedFor;
		var at = t < 0.7f ? Vector3.Lerp( liftedFrom, under, t / 0.7f )
			: t < 1.2f ? Vector3.Lerp( under, over, (t - 0.7f) / 0.5f )
			: Vector3.Lerp( over, floor, Math.Min( (t - 1.2f) / 0.4f, 1 ) );
		lifted.WorldPosition = WorldTransform.PointToWorld( at );
		if ( t < 1.6f && !Pilot.IsValid() && !Destroyed ) return;
		var who = lifted.GameObject;
		LetGo();
		SetHatch( false, who );
	}

	void LetGo()
	{
		if ( !lifted.IsValid() ) return;
		lifted.Body.Velocity = default;
		lifted.Body.MotionEnabled = liftMotion;
		if ( lifted.ColliderObject.IsValid() ) lifted.ColliderObject.Enabled = liftColliders;
		lifted = null;
	}

	[Rpc.Host]
	void SetHatch( bool open, GameObject who )
	{
		if ( !Destroyed && who.IsValid() && who.WorldPosition.Distance( HatchPoint ) < 10 * Meter ) HatchOpen = open;
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( Destroyed || e.Source?.GameObject.Root.GetComponent<PlayerController>() is not { } player ) return false;

		// Whichever of these the player is looking most nearly at.
		(string What, Vector3 Point)[] things =
		[
			("hatch", HatchPoint),
			("suit", WorldTransform.PointToWorld( ShipData.Suit )), ("cabinet", WorldTransform.PointToWorld( ShipData.Cabinet ))
		];
		var best = things.Where( t => player.EyePosition.Distance( t.Point ) < 3 * Meter && Miss( player, t.Point ) < 0.9f * Meter )
			.OrderBy( t => Miss( player, t.Point ) ).FirstOrDefault();
		switch ( best.What )
		{
			case "hatch":
				// Using it from inside is for getting out.
				dropped = Vector3.Dot( player.EyePosition - HatchPoint, WorldRotation.Up ) > 0 && !HatchOpen;
				SetHatch( !HatchOpen, player.GameObject );
				return true;
			case "suit":
				Show( SuitTaken ? "You hang the suit back up." : "You put on the suit." );
				TakeSuit( player.GameObject );
				return true;
			case "cabinet":
				Heal( player.GameObject );
				Show( "Patched up." );
				return true;
			default:
				return false;
		}
	}

	void Show( string text )
	{
		(message, messageEnds) = (text, 3);
		Log.Info( $"[ship] {text}" );
	}

	/// <summary>The suit will be a thing of its own. For now it just goes, with what goes with it.</summary>
	[Rpc.Host]
	void TakeSuit( GameObject who )
	{
		if ( !who.IsValid() || who.WorldPosition.Distance( Middle ) > 20 * Meter ) return;
		SuitTaken = !SuitTaken;
		Heard( "suit" );
	}

	[Rpc.Host]
	void Heal( GameObject who )
	{
		if ( !who.IsValid() || who.WorldPosition.Distance( Middle ) > 20 * Meter ) return;
		if ( who.Root.Components.GetAll<IDamageable>().FirstOrDefault( d => d.MaxHealth > 0 ) is not { } body ) return;
		// Players ignore harm below nothing, so their health is set outright.
		if ( body is not Component health || !Game.TypeLibrary.SetProperty( health, "Health", body.MaxHealth ) ) return;
		Heard( "heal" );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Heard( string cue ) => Play( cue );

	[Rpc.Host]
	void ToggleLights() => LightsOn = !LightsOn;

	protected override void Pressed()
	{
		if ( Input.Pressed( "flashlight" ) ) ToggleLights();
	}

	static int Side( Vector3 reach )
	{
		var abs = reach.Abs();
		return abs.x > abs.y && abs.x > abs.z ? (reach.x > 0 ? 0 : 1) : abs.y > abs.z ? (reach.y > 0 ? 2 : 3) : reach.z > 0 ? 4 : 5;
	}

	protected override void Knocked( float speed, Vector3 where )
	{
		if ( Destroyed ) return;
		if ( speed >= DoomSpeed )
		{
			Explode();
			return;
		}
		float damage = Math.Clamp( (speed - HurtSpeed) / (WreckSpeed - HurtSpeed), 0, 1 );
		int side = SideOf( where );
		if ( damage > 0 ) Hurt( side, Math.Max( damage, 0.15f ) );
		// What's behind the hull breaks by chance, more likely the harder the knock.
		float chance = speed < 12 ? 0 : speed < 30 ? speed / 30 * 0.33f : speed < 100 ? 0.33f + (speed - 30) / 70 * 0.17f : 0.5f + Math.Min( (speed - 100) / 100, 1 ) * 0.5f;
		Damage( side, chance );
		Impact( damage > 0.2f ? 2 : damage > 0 ? 1 : 0, speed > 30 );
	}

	protected override void Struck( float amount, Vector3 where )
	{
		if ( Destroyed ) return;
		int side = SideOf( where );
		Hurt( side, Math.Min( amount / 1000, 0.25f ) );
		Damage( side, Math.Min( amount / 500, 0.5f ) );
		Impact( 1, amount >= 60 );
	}

	/// <summary>Which side a point is on, by how far out it is compared to the ship's size.</summary>
	int SideOf( Vector3 where )
	{
		var at = WorldTransform.PointToLocal( where ) - Size.Center;
		var half = Size.Size / 2;
		return Side( new Vector3( at.x / half.x, at.y / half.y, at.z / half.z ) );
	}

	/// <summary>Wears a side's hull down. With none left, what's on that side comes off.</summary>
	void Hurt( int side, float damage )
	{
		integrity[side] = Math.Max( integrity[side] - damage, 0 );
		Breached |= 1 << side;
		if ( integrity[side] > 0 || (Detached & 1 << side) != 0 ) return;
		Detached |= 1 << side;
		// Losing the legs is survivable. Losing a module takes the ship's systems with it.
		if ( side is 0 or 2 or 3 )
		{
			(Failed, LightsOn, HatchOpen, Countdown) = (true, false, true, 0);
			Unseat();
		}
	}

	void Damage( int side, float chance )
	{
		// The engine is on the left, so it's the one most often reached from there.
		if ( Game.Random.Float() < chance * (side == 2 ? 1.2f : 0.2f) ) Break( Part.Engine );
		if ( Game.Random.Float() < chance )
			Break( side switch { 2 => Part.LeftThruster, 3 => Part.RightThruster, 4 => Part.FuelTank, 1 => Part.Electrical, _ => Part.Headlights } );
	}

	void Break( Part part )
	{
		if ( Has( part ) ) return;
		Broken |= (int)part;
		repair[part] = 0;
		if ( part == Part.Engine && !Failed ) Countdown = ReactorTime;
	}

	void Explode()
	{
		if ( Destroyed ) return;
		Destroyed = true;
		(HatchOpen, LightsOn, Countdown) = (false, false, 0);
		Unseat();
		Exploded();
	}

	/// <summary>Holding use by the reactor, from inside.</summary>
	[Rpc.Host]
	void Mend( GameObject who, float time )
	{
		if ( Destroyed || !Has( Part.Engine ) || !who.IsValid() || who.WorldPosition.Distance( WorldTransform.PointToWorld( ShipData.Reactor ) ) > 5 * Meter ) return;
		float done = repair.GetValueOrDefault( Part.Engine ) + Math.Min( time, 0.1f ) / PartRepairTime;
		repair[Part.Engine] = done;
		if ( done < 1 ) return;
		Broken &= ~(int)Part.Engine;
		Countdown = 0;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Exploded()
	{
		Play( "explode" );
		sinceBlast = 0;
		if ( Loaded( ShipData.Blast ) is not { } shape ) return;
		blast = Child( GameObject, "Explosion" );
		blast.LocalPosition = Size.Center;
		blast.LocalScale = 0.01f;
		var renderer = blast.AddComponent<ModelRenderer>();
		renderer.Model = shape;
		renderer.MaterialOverride = Material.Load( ShipData.BlastMaterial );
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		Glow( blast, new Color( 1, 0.5f, 0.2f ) * 6, 30 );
	}

	/// <summary>Throws off whatever has come loose, on each machine.</summary>
	void Shed()
	{
		if ( Destroyed )
		{
			foreach ( var name in pieces.Keys )
				if ( name is not ("cabin" or "hatch" or "suit") ) Throw( name );
			if ( thrown.Add( "" ) && GetComponent<ModelCollider>() is { } collider && Loaded( ShipData.Wreck ) is { } left ) collider.Model = left;
			return;
		}
		if ( (Detached & 1) != 0 ) Throw( "cockpit" );
		if ( (Detached & 4) != 0 ) Throw( "engine" );
		if ( (Detached & 8) != 0 ) Throw( "supplies" );
		if ( (Detached & 32) == 0 ) return;
		Throw( "gear_front" );
		Throw( "gear_left" );
		Throw( "gear_right" );
	}

	void Throw( string name )
	{
		if ( !thrown.Add( name ) || !pieces.TryGetValue( name, out var renderer ) ) return;
		renderer.Enabled = false;
		var rigid = GetComponent<Rigidbody>();
		var go = new GameObject( true, $"Ship {name}" ) { WorldTransform = WorldTransform };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.Tags.Add( "debris" );
		go.AddComponent<ModelRenderer>().Model = renderer.Model;
		go.AddComponent<ModelCollider>().Model = renderer.Model;
		var body = go.AddComponent<Rigidbody>();
		var away = (go.WorldTransform.PointToWorld( renderer.Model.Bounds.Center ) - Middle).Normal + Vector3.Up * 0.5f;
		body.Velocity = (rigid.IsValid() ? rigid.Velocity : default) + away * Game.Random.Float( 6, 12 ) * Meter;
		body.AngularVelocity = Vector3.Random * 3;
		debris.Add( go );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Impact( int weight, bool disrupts )
	{
		Play( weight == 2 ? "impactheavy" : weight == 1 ? "impactdamage" : "impactlight" );
		if ( disrupts ) flicker = 0;
	}

	/// <summary>Works on whatever else is damaged, parts first.</summary>
	[Rpc.Host]
	void Repair( Vector3 at, float time )
	{
		if ( Destroyed || at.Distance( Middle ) > 30 * Meter ) return;
		time = Math.Min( time, 0.1f );
		foreach ( var part in Enum.GetValues<Part>() )
		{
			if ( part == Part.Engine || !Has( part ) ) continue;
			float done = repair.GetValueOrDefault( part ) + time / PartRepairTime;
			repair[part] = done;
			if ( done >= 1 ) Broken &= ~(int)part;
			return;
		}
		for ( int i = 0; i < integrity.Length; i++ )
		{
			if ( (Breached & 1 << i) == 0 ) continue;
			integrity[i] = Math.Min( integrity[i] + time / HullRepairTime, 1 );
			if ( integrity[i] >= 1 ) Breached &= ~(1 << i);
			return;
		}
	}

	protected override void OnDisabled()
	{
		LetGo();
		base.OnDisabled();
		Loop( ref ambient, null, false );
		Loop( ref thruster, null, false );
		Loop( ref alarm, null, false );
	}

	protected override void OnDestroy()
	{
		foreach ( var piece in debris )
			if ( piece.IsValid() ) piece.Destroy();
	}
}

/// <summary>The ship as the spawn menu makes it.</summary>
internal sealed class ShipPrefab : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var hull = Model.Load( ShipData.Hull );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", "Ship" ).WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", ShipData.Preview );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, "Ship" ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "removable" );
			root.AddComponent<Ship>();
			// The game's attach point is the middle of a standing body, and the chair wants its feet.
			Craft.AddChair( root, ShipData.Seat + Vector3.Down * 0.9f * Space.Scale, ShipData.Seat + Vector3.Up * 0.85f * Space.Scale,
				ShipData.Seat + new Vector3( -1.2f, 0, -0.8f ) * Space.Scale );
			root.AddComponent<ModelCollider>().Model = hull;
			var body = root.AddComponent<Rigidbody>();
			body.MassOverride = 3000;
			body.AngularDamping = 2;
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
