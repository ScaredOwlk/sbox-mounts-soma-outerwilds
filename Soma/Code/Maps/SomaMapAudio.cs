using System;
using NVec3 = System.Numerics.Vector3;

namespace Soma.Maps;

/// <summary>
/// Plays a map's soundscapes: the background bed of whichever AreaType="Soundscape" box the listener is in
/// (highest priority wins), and fades the placed sounds those boxes name in or out.
/// </summary>
public sealed class SomaSoundscapes : Component
{
	internal List<SomaSoundscape> Scapes = [];

	sealed class Bed
	{
		public SoundHandle Handle;
		public float Base, Level;
	}

	readonly Dictionary<SomaSoundscape, Bed> beds = [];
	SomaSoundscape active;
	List<SomaMapSound> sounds;
	TimeUntil logged;

	protected override void OnUpdate()
	{
		var camera = Scene.Camera;
		if ( camera is null || Scapes.Count == 0 ) return;

		// s&box inches, Z up, back to HPL metres, Y up.
		var p = camera.WorldPosition;
		var hpl = new NVec3( p.y, p.z, p.x ) / SomaSpace.Inch;

		var now = Scapes.Where( s => s.Contains( hpl ) ).OrderByDescending( s => s.Priority ).FirstOrDefault();
		if ( now != active )
		{
			active = now;
			Log.Info( $"[SOMA MAP] Soundscape: {active?.Name ?? "none"}" );
		}

		foreach ( var scape in Scapes ) TickBed( scape, scape == active );
		TickSounds();
	}

	void TickBed( SomaSoundscape scape, bool isActive )
	{
		if ( string.IsNullOrEmpty( scape.Background ) ) return;

		if ( !beds.TryGetValue( scape, out var bed ) ) beds[scape] = bed = new Bed();
		var fade = isActive ? scape.FadeIn : scape.FadeOut;
		bed.Level = bed.Level.Approach( isActive ? 1f : 0f, Time.Delta / fade );

		if ( bed.Level <= 0.001f )
		{
			if ( bed.Handle.IsValid() ) bed.Handle.Stop( 0.1f );
			bed.Handle = null;
			return;
		}

		if ( !bed.Handle.IsValid() || bed.Handle.IsStopped )
		{
			bed.Handle = SomaAudio.Play2D( scape.Background, scape.BackgroundVolume, loop: true );
			if ( bed.Handle.IsValid() ) bed.Base = bed.Handle.Volume;
			else
			{
				// Not in the install, or can't be decoded. Don't retry every frame.
				bed.Level = 0f;
				scape.Background = null;
				return;
			}
		}

		bed.Handle.Volume = bed.Base * bed.Level;
	}

	void TickSounds()
	{
		sounds ??= Scene.GetAllComponents<SomaMapSound>().ToList();

		foreach ( var sound in sounds )
		{
			if ( !sound.IsValid() ) continue;
			var name = sound.GameObject.Name;

			var gated = false;
			var audible = true;
			var fade = 1f;

			foreach ( var scape in Scapes )
			{
				if ( scape.InNames.Contains( name, StringComparer.OrdinalIgnoreCase ) )
				{
					gated = true;
					audible &= scape == active;
					fade = scape == active ? scape.SoundFadeIn : scape.SoundFadeOut;
				}
				else if ( scape.OutNames.Contains( name, StringComparer.OrdinalIgnoreCase ) )
				{
					gated = true;
					audible &= scape != active;
					fade = scape == active ? scape.SoundFadeOut : scape.SoundFadeIn;
				}
			}

			if ( !gated ) continue;
			sound.TargetLevel = audible ? 1f : 0f;
			sound.FadeTime = fade;
		}
	}

	protected override void OnDisabled()
	{
		foreach ( var bed in beds.Values )
			if ( bed.Handle.IsValid() ) bed.Handle.Stop( 0.2f );
		beds.Clear();
		active = null;
		sounds = null;
	}
}

/// <summary>
/// Plays the ambient sounds a map's script creates: looped spots from OnStart, and the timer chains
/// (neighbours upstairs, music through the ceiling) that keep re-arming themselves.
/// </summary>
public sealed class SomaAmbience : Component
{
	internal SomaMapAmbience Data;
	/// <summary>Positions of every named object in the map, in s&amp;box space.</summary>
	internal Dictionary<string, Vector3> Positions = new( StringComparer.OrdinalIgnoreCase );

	readonly List<(float Due, string Function)> queue = [];
	readonly List<SoundHandle> loops = [];
	readonly List<(SomaAmbientCall Call, Vector3 Pos)> pending = [];
	TimeSince started;
	bool begun;

	protected override void OnEnabled()
	{
		begun = false;
	}

	void Begin()
	{
		begun = true;
		started = 0f;
		queue.Clear();
		pending.Clear();

		foreach ( var spot in Data.Spots )
		{
			if ( !Positions.TryGetValue( spot.Entity, out var pos ) ) { Log.Warning( $"[SOMA MAP] Ambient sound {spot.Event}: no object named {spot.Entity}" ); continue; }
			pending.Add( (spot, pos) );
		}

		foreach ( var root in Data.Roots ) Schedule( root.Function, root.Min, root.Max );
	}

	void Schedule( string function, float min, float max )
		=> queue.Add( (started + Game.Random.Float( min, max ), function) );

	protected override void OnUpdate()
	{
		if ( Data is null ) return;
		if ( !begun ) Begin();

		for ( var i = pending.Count - 1; i >= 0; i-- )
		{
			var (call, pos) = pending[i];
			var handle = SomaAudio.PlayAt( call.Event, pos, 1f, loop: true, range: 15f );
			if ( handle.IsValid() ) loops.Add( handle );
			else Log.Warning( $"[SOMA MAP] Couldn't play ambient loop {call.Event}" );
			pending.RemoveAt( i ); // one try each; a missing bank won't appear later
		}

		for ( var i = queue.Count - 1; i >= 0; i-- )
		{
			if ( queue[i].Due > started ) continue;
			var function = queue[i].Function;
			queue.RemoveAt( i );
			Run( function );
		}
	}

	void Run( string function )
	{
		if ( !Data.Timers.TryGetValue( function, out var timer ) ) return;

		foreach ( var call in timer.Calls )
		{
			if ( !Positions.TryGetValue( call.Entity, out var pos ) ) continue;
			if ( !SomaAudio.PlayAt( call.Event, pos, 1f, loop: false, range: 15f ).IsValid() )
				Log.Warning( $"[SOMA MAP] Couldn't play ambient sound {call.Event}" );
		}

		foreach ( var next in timer.Next ) Schedule( next.Function, next.Min, next.Max );
	}

	protected override void OnDisabled()
	{
		foreach ( var l in loops ) if ( l.IsValid() ) l.Stop( 0.2f );
		loops.Clear();
		queue.Clear();
		begun = false;
	}
}
