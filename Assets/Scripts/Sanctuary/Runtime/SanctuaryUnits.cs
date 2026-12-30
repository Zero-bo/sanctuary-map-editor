// The buildings and units a map's Lua places (SanctuaryMapScript), drawn on
// the map with the game's own models, materials and army colours. View only:
// nothing here is part of the .sanmap and nothing is saved.
//
// The scripts are run again when one of them changes on disk, so a script
// open in a text editor can be adjusted with the map in view. Heights follow
// the ground as the game sets them (host/units/unitsUtilities.lua): naval
// units on the water, anything placed at height 0 on the terrain.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Sanctuary
{
	public class SanctuaryUnits : MonoBehaviour
	{
		sealed class Batch
		{
			public string Id;
			public SanctuaryMapScript.Army Army;
			public bool Group;
			public readonly List<SanctuaryMapScript.Placed> Units = new List<SanctuaryMapScript.Placed>();
			public Mesh Mesh;
			public Material Material;
			public Matrix4x4 Local = Matrix4x4.identity;
			public bool OnWater, UnitShader, Wreck;
			public int Handle;
			public float[] Heights; // metres, as last drawn
		}

		const string VisiblePref = "SanctuaryUnitsVisible", GroupsPref = "SanctuaryUnitGroupsVisible";
		static readonly Color StoredColour = new Color(0.45f, 0.45f, 0.45f);

		static SanctuaryUnits current;
		static readonly List<Batch> batches = new List<Batch>();
		static InstancedBatchRenderer renderer, groupRenderer;
		static string stamp = "";
		float nextCheck;

		public static SanctuaryMapScript.Result Result { get; private set; } = new SanctuaryMapScript.Result();
		/// Goes up each time the scripts are read again.
		public static int Version { get; private set; }

		public static bool Visible
		{
			get => PlayerPrefs.GetInt(VisiblePref, 1) == 1;
			set { if (value != Visible) PlayerPrefs.SetInt(VisiblePref, value ? 1 : 0); }
		}

		/// Also show the units stored in <map>_data.lua that no script spawned.
		public static bool ShowGroups
		{
			get => PlayerPrefs.GetInt(GroupsPref, 0) == 1;
			set { if (value != ShowGroups) PlayerPrefs.SetInt(GroupsPref, value ? 1 : 0); }
		}

		public static int Count => Result.Placed.Count(p => p.Kind != SanctuaryMapScript.Kind.Group);
		public static int GroupCount => Result.Placed.Count(p => p.Kind == SanctuaryMapScript.Kind.Group);

		public static bool Shows(SanctuaryMapScript.Placed p) => Visible && (p.Kind != SanctuaryMapScript.Kind.Group || ShowGroups);

		public static void Clear()
		{
			Drop();
			Result = new SanctuaryMapScript.Result();
			stamp = "";
			Version++;
		}

		static void Drop()
		{
			renderer?.Clear();
			groupRenderer?.Clear();
			batches.Clear();
		}

		/// Runs the open map's scripts and shows what they place.
		public static void Load()
		{
			if (current == null) current = new GameObject("SanctuaryUnits").AddComponent<SanctuaryUnits>();
			Drop();
			var watch = System.Diagnostics.Stopwatch.StartNew();
			stamp = SanctuaryMapScript.Stamp();
			Result = SanctuaryMapScript.Run();
			Version++;
			long ran = watch.ElapsedMilliseconds;
			try { Build(); }
			catch (Exception e) { Result.Errors.Add("not drawn: " + e.Message); Debug.LogException(e); }
			if (!Result.HasScript && !Result.HasData && Result.Errors.Count == 0) return;
			Debug.Log($"Sanctuary map script: {Count} placed by {Result.Armies.Count(a => a.Relation != "player")} scripted armies, {GroupCount} stored in groups, " +
				$"{Result.Errors.Count} errors ({ran} ms to run, {watch.ElapsedMilliseconds - ran} ms to draw); {string.Join(", ", Result.Files)}");
			foreach (var e in Result.Errors) Debug.LogWarning("Sanctuary map script: " + e);
			foreach (var w in Result.Warnings) Debug.Log("Sanctuary map script warning: " + w);
		}

		/// The army's colour in game: the numbers its shader is given.
		public static Color ArmyColour(SanctuaryMapScript.Army army)
		{
			var c = Result.ArmyColors;
			return army != null && army.ColorId > 0 && army.ColorId <= c.Count ? c[army.ColorId - 1] : StoredColour;
		}

		static void Build()
		{
			var by = new Dictionary<(string, SanctuaryMapScript.Army, bool), Batch>();
			foreach (var p in Result.Placed)
			{
				bool group = p.Kind == SanctuaryMapScript.Kind.Group;
				var key = (p.Id.ToLowerInvariant(), p.Army, group);
				if (!by.TryGetValue(key, out var b))
				{
					by[key] = b = new Batch { Id = p.Id, Army = p.Army, Group = group };
					Prepare(b, p.Kind);
					batches.Add(b);
				}
				b.Units.Add(p);
			}
			foreach (var b in batches)
			{
				if (b.Mesh == null) continue;
				var r = b.Group ? groupRenderer ??= new InstancedBatchRenderer() : renderer ??= new InstancedBatchRenderer();
				b.Handle = r.Add(b.Mesh, new[] { b.Material }, 0, ShadowCastingMode.On);
				Place(b, true);
			}
		}

		static void Prepare(Batch b, SanctuaryMapScript.Kind kind)
		{
			if (kind == SanctuaryMapScript.Kind.Prop)
			{
				// Wrecks are put together by the game when it starts; other
				// props are looked up by their file's name.
				string file = "/" + b.Id;
				string stem = SanGamedata.StemsWithExtension(".santp").FirstOrDefault(s => s.EndsWith(file, StringComparison.OrdinalIgnoreCase));
				if (stem != null && SanctuaryProps.Assets(stem + ".santp", out var mesh, out var material)) { b.Mesh = mesh; b.Material = material; return; }
				const string wreck = "_Wreckage";
				if (!b.Id.EndsWith(wreck, StringComparison.OrdinalIgnoreCase)) return;
				Unit(b, b.Id.Substring(0, b.Id.Length - wreck.Length));
				b.Wreck = true;
				return;
			}
			Unit(b, b.Id);
		}

		static void Unit(Batch b, string id)
		{
			var m = SanctuaryUnitCatalog.GetModel(id);
			b.OnWater = SanctuaryUnitCatalog.Get(id)?.OnWater == true;
			if (m.Mesh == null) return;
			b.Mesh = m.Mesh;
			b.Local = m.Local;
			b.Material = m.Material;
			b.UnitShader = b.Material.HasProperty("_TeamColor");
		}

		public static float HeightOf(SanctuaryMapScript.Placed p, bool onWater)
		{
			var map = SanctuaryMapLoader.Folder?.Map;
			if (onWater && map != null && map.HasWater) return (float)map.WaterLevel;
			return onWater || p.Position.y == 0 ? (float)SanctuaryProps.GroundAt(p.Position.x, p.Position.z) : p.Position.y;
		}

		static void Place(Batch b, bool force)
		{
			bool moved = force || b.Heights == null;
			var h = moved ? new float[b.Units.Count] : b.Heights;
			for (int i = 0; i < h.Length; i++)
			{
				float y = HeightOf(b.Units[i], b.OnWater);
				if (Mathf.Abs(y - h[i]) < 0.01f) continue;
				h[i] = y;
				moved = true;
			}
			b.Heights = h;
			if (!moved || b.Handle == 0) return;
			float size = SanctuaryMapLoader.Size;
			var m = new Matrix4x4[h.Length];
			for (int i = 0; i < m.Length; i++)
			{
				var p = b.Units[i];
				m[i] = Matrix4x4.TRS(new Vector3(p.Position.x, h[i], p.Position.z - size) / 10f, p.Rotation, Vector3.one / 10f) * b.Local;
			}
			// The army colour goes to the shader as the game's Lua has it, unconverted.
			(b.Group ? groupRenderer : renderer).SetInstances(b.Handle, m, b.UnitShader ? (Vector4)ArmyColour(b.Army) : (Vector4?)null, new Vector4(0, b.Wreck ? 1 : 0, 0, 0));
		}

		/// The placed thing at (x, z) metres that is shown, or null: the one
		/// whose footprint holds the point, nearest its middle.
		public static SanctuaryMapScript.Placed Pick(float x, float z)
		{
			SanctuaryMapScript.Placed best = null;
			float bestShare = 1;
			foreach (var p in Result.Placed)
			{
				if (!Shows(p)) continue;
				float d = Vector2.Distance(new Vector2(x, z), new Vector2(p.Position.x, p.Position.z)) / Radius(p.Id);
				if (d < bestShare) { bestShare = d; best = p; }
			}
			return best;
		}

		/// Half a unit's width in metres, at least 1.
		public static float Radius(string id)
		{
			if (SanctuaryUnitCatalog.Get(id) == null) return 2f;
			var b = SanctuaryUnitCatalog.GetModel(id).Bounds;
			return Mathf.Max(1f, Mathf.Max(b.extents.x, b.extents.z));
		}

		void Update()
		{
			bool active = SanctuaryMapLoader.IsActive && SanctuaryMapLoader.Loaded;
			if (renderer != null) renderer.Visible = active && Visible;
			if (groupRenderer != null) groupRenderer.Visible = active && Visible && ShowGroups;
			if (!active || Time.unscaledTime < nextCheck) return;
			nextCheck = Time.unscaledTime + 1f;
			if (SanctuaryMapScript.Stamp() != stamp) { Load(); return; }
			if (Visible) foreach (var b in batches) if (b.Handle != 0) Place(b, false); // the ground may have been edited
		}

		void OnDestroy()
		{
			Drop();
			renderer?.Dispose(); groupRenderer?.Dispose();
			renderer = groupRenderer = null;
		}
	}
}