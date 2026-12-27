using System;
using System.Collections.Generic;
using System.IO;
using Sandbox;

namespace Soma;

sealed class SomaDynamicPrefabLoader( string path, Func<PrefabFile> build ) : ResourceLoader<SomaMount>
{
	readonly string _path = path;
	readonly Func<PrefabFile> _build = build;
	PrefabFile _prefab;

	protected override object Load() => _prefab ??= _build();

	protected override void Shutdown()
	{
		if ( _prefab is not null )
		{
			PrefabBuilder.Destroy( _prefab );
			_prefab = null;
		}
		base.Shutdown();
	}
}

public sealed class SomaWeaponMenuEntry
{
	public string Id { get; set; } = string.Empty;
	public string DisplayName { get; set; } = string.Empty;
	public string Category { get; set; } = string.Empty;
	public string PrefabPath { get; set; } = string.Empty;
	public string EntitySourcePath { get; set; } = string.Empty;
	public string ToolMaterialPath { get; set; } = string.Empty;
	public string ToolIllumPath { get; set; } = string.Empty;
	public string HandsModelPath { get; set; } = string.Empty;
	public string HandsMaterialPath { get; set; } = string.Empty;
	public string HandsIllumPath { get; set; } = string.Empty;
	public string DrawAnim { get; set; } = string.Empty;
	public string IdleAnim { get; set; } = string.Empty;
	public string HolsterAnim { get; set; } = string.Empty;
	public string PrimaryUseAnim { get; set; } = string.Empty;
	public string SecondaryUseAnim { get; set; } = string.Empty;
	public string PrimaryBindingHint { get; set; } = string.Empty;
	public string SecondaryBindingHint { get; set; } = string.Empty;
}

static class SomaWeapons
{
	public const string MountPrefix = "mount://soma";
	public const string DivingHandsRoot = "SOMA/entities/character/player/hands";
	public const string DivingHandsModel = $"{MountPrefix}/entities/character/player/hands/hands_diving.ent.vmdl";
	public const string DivingHandsDae = "SOMA/entities/character/player/hands/hands_diving.DAE";
	public const string DivingHandsMaterial = "SOMA/entities/character/player/hands/hands_diving.mat";
	public const string DivingHandsIllum = "SOMA/entities/character/player/hands/hands_diving_illlum.dds";
	public const string PlayerAnimsRoot = "SOMA/entities/character/player/hands/animations";

	public const string OmnitoolEntityPath = $"{MountPrefix}/entities/station/gameplay/omnitool/omnitool.ent.vmdl";
	public const string OmnitoolCortexEntityPath = $"{MountPrefix}/entities/station/gameplay/omnitool/omnitool.ent.vmdl";
	public const string StunrodEntityPath = $"{MountPrefix}/entities/oceanbottom/tools/stunrod/stunrod.ent.vmdl";

	public static IReadOnlyList<SomaWeaponMenuEntry> MenuEntries { get; } = new[]
	{
		new SomaWeaponMenuEntry
		{
			Id = "soma_stungun",
			DisplayName = "Stungun",
			Category = "SOMA / Weapons",
			PrefabPath = "weapons/soma_stungun.prefab",
			EntitySourcePath = StunrodEntityPath,
			HandsModelPath = DivingHandsModel,
			HandsMaterialPath = DivingHandsMaterial,
			HandsIllumPath = DivingHandsIllum,
			DrawAnim = $"{PlayerAnimsRoot}/tool_stunrod_draw.anm",
			IdleAnim = $"{PlayerAnimsRoot}/tool_stunrod_idle.anm",
			HolsterAnim = $"{PlayerAnimsRoot}/tool_stunrod_holster.anm",
			PrimaryUseAnim = $"{PlayerAnimsRoot}/tool_stunrod_prod.anm",
			SecondaryUseAnim = string.Empty,
			PrimaryBindingHint = "Discharge shock arc",
			SecondaryBindingHint = string.Empty
		},
		new SomaWeaponMenuEntry
		{
			Id = "soma_omnitool",
			DisplayName = "Omnitool",
			Category = "SOMA / Tools",
			PrefabPath = "weapons/soma_omnitool.prefab",
			EntitySourcePath = OmnitoolEntityPath,
			HandsModelPath = DivingHandsModel,
			HandsMaterialPath = DivingHandsMaterial,
			HandsIllumPath = DivingHandsIllum,
			DrawAnim = $"{PlayerAnimsRoot}/tool_omnitool_draw.anm",
			IdleAnim = $"{PlayerAnimsRoot}/tool_omnitool_idle.anm",
			HolsterAnim = $"{PlayerAnimsRoot}/tool_omnitool_holster.anm",
			PrimaryUseAnim = $"{PlayerAnimsRoot}/tool_omnitool_use_panel.anm",
			SecondaryUseAnim = $"{PlayerAnimsRoot}/tool_omnitool_use_panel.anm",
			PrimaryBindingHint = "Short-range pulse",
			SecondaryBindingHint = "Diagnostic / scan ping"
		},
		new SomaWeaponMenuEntry
		{
			Id = "soma_omnitool_cortex",
			DisplayName = "Omnitool Cortex",
			Category = "SOMA / Tools",
			PrefabPath = "weapons/soma_omnitool_cortex.prefab",
			EntitySourcePath = OmnitoolCortexEntityPath,
			HandsModelPath = DivingHandsModel,
			HandsMaterialPath = DivingHandsMaterial,
			HandsIllumPath = DivingHandsIllum,
			DrawAnim = $"{PlayerAnimsRoot}/tool_omnitool_cortex_draw.anm",
			IdleAnim = $"{PlayerAnimsRoot}/tool_omnitool_cortex_idle.anm",
			HolsterAnim = $"{PlayerAnimsRoot}/tool_omnitool_cortex_holster.anm",
			PrimaryUseAnim = $"{PlayerAnimsRoot}/tool_omnitool_cortex_use_panel.anm",
			SecondaryUseAnim = $"{PlayerAnimsRoot}/tool_omnitool_cortex_use_panel.anm",
			PrimaryBindingHint = "Cortex pulse",
			SecondaryBindingHint = "Cortex diagnostic / scan ping"
		}
	};

	internal static GameObject CreateWeaponHierarchy<T>( SomaWeaponMenuEntry entry, Action<T> configure = null )
		where T : SomaDivingToolBase, new()
	{
		var root = new GameObject( true, $"SOMA {entry.DisplayName}" );

		var tool = root.AddComponent<T>();
		tool.DisplayName = entry.DisplayName;
		tool.UsesAmmo = false;
		tool.ApplyDivingRigConfig( entry );
		configure?.Invoke( tool );

		return root;
	}

	private static PrefabFile BuildPrefab<T>( string name, SomaWeaponMenuEntry entry, Action<T> configure )
		where T : SomaDivingToolBase, new()
	{
		var builder = new PrefabBuilder().WithName( entry.PrefabPath );
		using ( builder.Scope() )
		{
			CreateWeaponHierarchy( entry, configure );
		}
		return builder.Create();
	}

	internal static void RegisterPrefabs( SomaMount mount, MountContext context )
	{
		mount.AddWeaponPrefab( context, "weapons/soma_stungun.prefab", () =>
			BuildPrefab<SomaStungun>( "SOMA Stungun", MenuEntries[0], _ => { } ) );

		mount.AddWeaponPrefab( context, "weapons/soma_omnitool.prefab", () =>
			BuildPrefab<SomaOmnitool>( "SOMA Omnitool", MenuEntries[1], _ => { } ) );

		mount.AddWeaponPrefab( context, "weapons/soma_omnitool_cortex.prefab", () =>
			BuildPrefab<SomaOmnitoolCortex>( "SOMA Omnitool Cortex", MenuEntries[2], _ => { } ) );
	}

	public static GameObject SpawnFromMenu( string entryId, Vector3 position, Rotation rotation )
	{
		SomaWeaponMenuEntry match = null;
		foreach ( var entry in MenuEntries )
		{
			if ( string.Equals( entry.Id, entryId, StringComparison.OrdinalIgnoreCase ) )
			{
				match = entry;
				break;
			}
		}

		if ( match == null )
		{
			Log.Warning( $"[SomaWeapons] Unknown menu entry '{entryId}'" );
			return null;
		}

		GameObject go = match.Id.ToLowerInvariant() switch
		{
			"soma_stungun" => CreateWeaponHierarchy<SomaStungun>( match ),
			"soma_omnitool_cortex" => CreateWeaponHierarchy<SomaOmnitoolCortex>( match ),
			_ => CreateWeaponHierarchy<SomaOmnitool>( match )
		};

		go.WorldPosition = position;
		go.WorldRotation = rotation;
		return go;
	}
}

public abstract partial class SomaDivingToolBase : BaseCombatWeapon
{
	[Property] public string HandsModelPath { get; set; } = SomaWeapons.DivingHandsModel;
	[Property] public string HandsMaterialPath { get; set; } = SomaWeapons.DivingHandsMaterial;
	[Property] public string HandsIllumPath { get; set; } = SomaWeapons.DivingHandsIllum;
	[Property] public string ToolEntityPath { get; set; } = string.Empty;
	[Property] public string ToolMaterialPath { get; set; } = string.Empty;
	[Property] public string ToolIllumPath { get; set; } = string.Empty;
	[Property] public string DrawAnimation { get; set; } = string.Empty;
	[Property] public string IdleAnimation { get; set; } = string.Empty;
	[Property] public string HolsterAnimation { get; set; } = string.Empty;
	[Property] public string PrimaryAnimation { get; set; } = string.Empty;
	[Property] public string SecondaryAnimation { get; set; } = string.Empty;
	[Property] public Vector3 ViewmodelOffset { get; set; } = Vector3.Zero;
	[Property] public Rotation ViewmodelRotation { get; set; } = Rotation.Identity;
	[Property] public Vector3 ToolLocalOffset { get; set; } = new Vector3( 8f, -10f, -6f );
	[Property] public Rotation ToolLocalRotation { get; set; } = Rotation.Identity;

	GameObject _viewmodelRoot;
	GameObject _handsGo;
	SkinnedModelRenderer _handsRenderer;
	GameObject _weaponVisualGo;
	string _activeSequence = string.Empty;
	bool _activeLoop;
	string _oneShotAnim;
	TimeSince _sinceOneShot;
	float _oneShotDuration;
	bool _playedDraw;
	bool _rigBuilt;

	protected override void OnEnabled()
	{
		try
		{
			if ( !GameObject.IsValid() || Scene is null ) return;

			BuildRigOnce();
			AttachToCamera();
			SetRigVisible( true );
			_playedDraw = false;
			_activeSequence = string.Empty;
			PlayDrawAnimation();
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[SomaWeapons:{DisplayName}] OnEnabled guard caught: {ex.Message}" );
		}
	}

	protected override void OnDisabled()
	{
		try
		{
			DestroyRig();
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[SomaWeapons:{DisplayName}] OnDisabled guard caught: {ex.Message}" );
		}
	}

	protected override void OnDestroy()
	{
		try
		{
			DestroyRig();
		}
		catch { }
		base.OnDestroy();
	}

	protected override void OnUpdate()
	{
		try
		{
			if ( !GameObject.IsValid() || Scene is null ) return;
			if ( !_rigBuilt ) BuildRigOnce();
			if ( !_viewmodelRoot.IsValid() ) return;

			AttachToCamera();
			UpdateAnimationState();
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[SomaWeapons:{DisplayName}] OnUpdate guard caught: {ex.Message}" );
		}
	}

	GameObject FindPlayerCameraObject()
	{
		if ( !GameObject.IsValid() ) return null;

		var current = GameObject.Parent;
		while ( current.IsValid() )
		{
			var cam = current.GetComponentInChildren<CameraComponent>( includeDisabled: false );
			if ( cam.IsValid() && cam.GameObject.IsValid() )
				return cam.GameObject;

			current = current.Parent;
		}

		var sceneCam = Scene?.Camera;
		if ( sceneCam.IsValid() && sceneCam.GameObject.IsValid() )
			return sceneCam.GameObject;

		return null;
	}

	void AttachToCamera()
	{
		if ( !_viewmodelRoot.IsValid() ) return;

		var camObj = FindPlayerCameraObject();
		var desiredParent = camObj.IsValid() ? camObj : GameObject;
		if ( !desiredParent.IsValid() ) return;

		if ( _viewmodelRoot.Parent != desiredParent )
		{
			_viewmodelRoot.SetParent( desiredParent, false );
		}

		_viewmodelRoot.LocalPosition = ViewmodelOffset;
		_viewmodelRoot.LocalRotation = ViewmodelRotation;
	}

	void SetRigVisible( bool visible )
	{
		if ( _viewmodelRoot.IsValid() )
		{
			_viewmodelRoot.Enabled = visible;
		}
	}

	void DestroyRig()
	{
		if ( _viewmodelRoot.IsValid() )
		{
			_viewmodelRoot.Destroy();
		}
		_viewmodelRoot = null;
		_handsGo = null;
		_handsRenderer = null;
		_weaponVisualGo = null;
		_activeSequence = string.Empty;
		_oneShotAnim = null;
		_rigBuilt = false;
	}

	void BuildRigOnce()
	{
		if ( _rigBuilt && _viewmodelRoot.IsValid() ) return;
		if ( !GameObject.IsValid() ) return;

		DestroyRig();

		_viewmodelRoot = new GameObject( true, $"SOMA_{DisplayName}_Viewmodel" );
		_viewmodelRoot.Flags |= GameObjectFlags.NotSaved;

		_handsGo = new GameObject( true, "DivingHands" );
		_handsGo.SetParent( _viewmodelRoot, false );
		_handsGo.LocalPosition = Vector3.Zero;
		_handsGo.LocalRotation = Rotation.Identity;

		_handsRenderer = _handsGo.AddComponent<SkinnedModelRenderer>();
		_handsRenderer.UseAnimGraph = false;

		if ( !string.IsNullOrWhiteSpace( HandsModelPath ) )
		{
			var loadedHands = Model.Load( HandsModelPath );
			if ( loadedHands is not null )
				_handsRenderer.Model = loadedHands;
			else
				Log.Warning( $"[SomaWeapons] Failed to load hands model '{HandsModelPath}'" );
		}

		_weaponVisualGo = new GameObject( true, $"{DisplayName}Mesh" );
		_weaponVisualGo.SetParent( _viewmodelRoot, false );
		_weaponVisualGo.LocalPosition = ToolLocalOffset;
		_weaponVisualGo.LocalRotation = ToolLocalRotation;

		var weaponRenderer = _weaponVisualGo.AddComponent<ModelRenderer>();
		if ( !string.IsNullOrWhiteSpace( ToolEntityPath ) )
		{
			var loadedTool = Model.Load( ToolEntityPath );
			if ( loadedTool is not null )
				weaponRenderer.Model = loadedTool;
			else
				Log.Warning( $"[SomaWeapons] Failed to load tool model '{ToolEntityPath}'" );
		}

		_rigBuilt = true;
		AttachToCamera();
	}

	static string ToSequenceName( string animPath )
	{
		if ( string.IsNullOrWhiteSpace( animPath ) ) return string.Empty;
		var normalized = animPath.Replace( '\\', '/' );
		var fileName = Path.GetFileName( normalized );
		var dot = fileName.IndexOf( '.' );
		return dot >= 0 ? fileName[..dot] : fileName;
	}

	protected void InvokeSequence( string animPath, bool loop, bool oneShot = false )
	{
		if ( string.IsNullOrWhiteSpace( animPath ) ) return;

		var seqName = ToSequenceName( animPath );
		if ( !_handsRenderer.IsValid() || _handsRenderer.Sequence is null ) return;

		var sameSeq = string.Equals( _activeSequence, seqName, StringComparison.OrdinalIgnoreCase ) && _activeLoop == loop;
		if ( !sameSeq )
		{
			_activeSequence = seqName;
			_activeLoop = loop;
			_handsRenderer.Sequence.Name = seqName;
			_handsRenderer.Sequence.Looping = loop;
			Log.Trace( $"[SomaWeapons:{DisplayName}] Anim -> {seqName} ({animPath}, loop={loop})" );
		}

		if ( oneShot )
		{
			_oneShotAnim = seqName;
			_sinceOneShot = 0;
			var dur = _handsRenderer.Sequence.Duration;
			_oneShotDuration = dur > 0.01f ? dur : 0.6f;
		}
	}

	public void PlayDrawAnimation()
	{
		if ( string.IsNullOrWhiteSpace( DrawAnimation ) ) return;
		_playedDraw = true;
		InvokeSequence( DrawAnimation, loop: false, oneShot: true );
	}

	public void PlayIdleAnimation()
	{
		if ( string.IsNullOrWhiteSpace( IdleAnimation ) ) return;
		_oneShotAnim = null;
		InvokeSequence( IdleAnimation, loop: true, oneShot: false );
	}

	public void PlayHolsterAnimation()
	{
		if ( string.IsNullOrWhiteSpace( HolsterAnimation ) ) return;
		_oneShotAnim = null;
		InvokeSequence( HolsterAnimation, loop: false, oneShot: false );
	}

	public void PlayPrimaryUseAnimation()
	{
		if ( string.IsNullOrWhiteSpace( PrimaryAnimation ) ) return;
		InvokeSequence( PrimaryAnimation, loop: false, oneShot: true );
	}

	public void PlaySecondaryUseAnimation()
	{
		if ( string.IsNullOrWhiteSpace( SecondaryAnimation ) ) return;
		InvokeSequence( SecondaryAnimation, loop: false, oneShot: true );
	}

	void UpdateAnimationState()
	{
		if ( !_handsRenderer.IsValid() || _handsRenderer.Sequence is null ) return;

		if ( !_playedDraw )
		{
			PlayDrawAnimation();
			return;
		}

		if ( !string.IsNullOrEmpty( _oneShotAnim ) )
		{
			if ( _sinceOneShot >= _oneShotDuration )
			{
				_oneShotAnim = null;
				PlayIdleAnimation();
			}
			return;
		}

		var idleSeq = ToSequenceName( IdleAnimation );
		if ( !string.IsNullOrEmpty( idleSeq ) && !string.Equals( _activeSequence, idleSeq, StringComparison.OrdinalIgnoreCase ) )
		{
			PlayIdleAnimation();
		}
	}

	internal void ApplyDivingRigConfig( SomaWeaponMenuEntry entry )
	{
		HandsModelPath = entry.HandsModelPath;
		HandsMaterialPath = entry.HandsMaterialPath;
		HandsIllumPath = entry.HandsIllumPath;
		ToolEntityPath = entry.EntitySourcePath;
		ToolMaterialPath = entry.ToolMaterialPath;
		ToolIllumPath = entry.ToolIllumPath;
		DrawAnimation = entry.DrawAnim;
		IdleAnimation = entry.IdleAnim;
		HolsterAnimation = entry.HolsterAnim;
		PrimaryAnimation = entry.PrimaryUseAnim ?? string.Empty;
		SecondaryAnimation = entry.SecondaryUseAnim ?? string.Empty;
	}
}

public partial class SomaStungun : SomaDivingToolBase
{
	[Property] public float ShockDamage { get; set; } = 35f;
	[Property] public float ShockRange { get; set; } = 360f;
	[Property] public float ArcRadius { get; set; } = 6f;
	[Property] public float HitForce { get; set; } = 250f;
	[Property] public string DischargeSound { get; set; } = "player/ui/glitch";

	public SomaStungun()
	{
		ToolEntityPath = SomaWeapons.StunrodEntityPath;
		DrawAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_stunrod_draw.anm";
		IdleAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_stunrod_idle.anm";
		HolsterAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_stunrod_holster.anm";
		PrimaryAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_stunrod_prod.anm";
	}

	public override void PrimaryAttack()
	{
		PlayPrimaryUseAnimation();
		ShootEffects();
		SomaAudio.PlayAt( DischargeSound, WorldPosition, range: 24f );
		ShootBullet( distance: ShockRange, radius: ArcRadius, damage: ShockDamage, force: HitForce );
	}
}

public partial class SomaOmnitool : SomaDivingToolBase
{
	[Property] public float ArcDamage { get; set; } = 15f;
	[Property] public float ArcRange { get; set; } = 140f;
	[Property] public float ArcRadius { get; set; } = 10f;
	[Property] public float ScanRange { get; set; } = 800f;
	[Property] public string PulseSound { get; set; } = "player/ui/time_glitch";

	public SomaOmnitool()
	{
		ToolEntityPath = SomaWeapons.OmnitoolEntityPath;
		DrawAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_draw.anm";
		IdleAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_idle.anm";
		HolsterAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_holster.anm";
		PrimaryAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_use_panel.anm";
		SecondaryAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_use_panel.anm";
	}

	public override void PrimaryAttack()
	{
		PlayPrimaryUseAnimation();
		ShootEffects();
		SomaAudio.PlayAt( PulseSound, WorldPosition, range: 18f );
		ShootBullet( distance: ArcRange, radius: ArcRadius, damage: ArcDamage, force: 120f );
	}

	public override void SecondaryAttack()
	{
		PlaySecondaryUseAnimation();

		var cam = Scene?.Camera;
		if ( !cam.IsValid() ) return;

		var trace = Scene.Trace.Ray( cam.WorldPosition, cam.WorldPosition + cam.WorldRotation.Forward * ScanRange )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		var targetName = trace.Hit ? trace.GameObject?.Name ?? "unknown" : "nothing";
		Log.Info( $"[SOMA {DisplayName}] Scan -> {targetName} (dist: {trace.Distance / SomaEntity.Metre:0.0}m)" );
	}
}

public partial class SomaOmnitoolCortex : SomaOmnitool
{
	public SomaOmnitoolCortex()
	{
		DisplayName = "Omnitool Cortex";
		ToolEntityPath = SomaWeapons.OmnitoolCortexEntityPath;
		DrawAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_cortex_draw.anm";
		IdleAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_cortex_idle.anm";
		HolsterAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_cortex_holster.anm";
		PrimaryAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_cortex_use_panel.anm";
		SecondaryAnimation = $"{SomaWeapons.PlayerAnimsRoot}/tool_omnitool_cortex_use_panel.anm";
	}
}