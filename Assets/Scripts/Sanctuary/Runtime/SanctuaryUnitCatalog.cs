// The game's units: what their templates say (lua/common/units/unitsTemplates/
// <id>/<id>.santp) and the model and material the game draws them with
// (unitTemplateLoader.lua: Units/<id>/LOD0/<id>_lod0.fbx and .mat).
//
// Unit models are skinned. Each is put in its rest pose once and kept as a
// plain mesh, so any number can be drawn as props are. Most models' rest pose
// is their raw mesh; about one in seven isn't, or is built at another scale.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Sanctuary
{
	public static class SanctuaryUnitCatalog
	{
		public sealed class Info
		{
			public string Id, Name;
			public HashSet<string> Tags = new HashSet<string>();
			/// "OK", or why a unit can't be relied on, from the game's own list
			/// (lua/AI/dev stuff/_unitStatusText.lua); null when not listed.
			public string Status;
			public bool HasModel;
			public string Faction => Id.Length < 2 ? "Other" : Id[1] == 'e' ? "EDA" : Id[1] == 'c' ? "Chosen" : Id[1] == 'g' ? "Guard" : "Other";
			public string Group => Tags.Contains("STRUCTURE") ? "Buildings" : Tags.Contains("AIR") ? "Air" : Tags.Contains("NAVAL") ? "Naval" : "Land";
			/// Sits on the water (common/layers.lua).
			public bool OnWater => Tags.Contains("NAVAL") && !Tags.Contains("NAVAL_TECH_CENTRE");
			public bool Usable => Status == null || Status == "OK";
		}

		public sealed class Model
		{
			public Mesh Mesh;
			public Material Material; // the game's own, shared: don't change it
			public Matrix4x4 Local = Matrix4x4.identity; // mesh to unit
			public Bounds Bounds; // in unit space, metres
			public string Error;
		}

		static string loadedFrom;
		static readonly Dictionary<string, Info> infos = new Dictionary<string, Info>(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, Model> models = new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);

		public static string ModelPath(string id) => $"Units/{id}/LOD0/{id}_lod0.fbx";
		static string MaterialPath(string id) => $"Units/{id}/LOD0/{id}_lod0.mat";

		static void EnsureLoaded()
		{
			string engine = SanctuaryPaths.EngineDir;
			if (engine == null || loadedFrom == engine) return;
			loadedFrom = engine;
			infos.Clear();
			string dir = Path.Combine(engine, "lua", "common", "units", "unitsTemplates");
			if (!Directory.Exists(dir)) return;
			var status = new Dictionary<string, string>();
			try
			{
				string list = Path.Combine(engine, "lua", "AI", "dev stuff", "_unitStatusText.lua");
				if (File.Exists(list))
					foreach (Match m in Regex.Matches(File.ReadAllText(list), @"^\s*(\w+)\s*=\s*""([^""]*)""", RegexOptions.Multiline))
						status[m.Groups[1].Value] = m.Groups[2].Value;
			}
			catch (IOException) { }
			foreach (var d in Directory.GetDirectories(dir))
			{
				string id = Path.GetFileName(d), file = Path.Combine(d, id + ".santp");
				if (!File.Exists(file)) continue;
				try
				{
					string text = File.ReadAllText(file);
					var name = Regex.Match(text, @"displayName\s*=\s*""([^""]*)""");
					// The top-level tags: weapons have lists of the same name deeper in.
					var tags = Regex.Match(text, @"^(?: {4}|\t)tags\s*=\s*\{([^}]*)\}", RegexOptions.Multiline);
					var info = new Info { Id = id, Name = name.Success ? name.Groups[1].Value : id, HasModel = SanGamedata.IsBundleAsset(ModelPath(id)) };
					foreach (Match t in Regex.Matches(tags.Groups[1].Value, @"""([^""]*)""")) info.Tags.Add(t.Groups[1].Value);
					status.TryGetValue(id, out info.Status);
					infos[id] = info;
				}
				catch (IOException e) { Debug.LogWarning("Unit template " + id + ": " + e.Message); }
			}
			Debug.Log($"Sanctuary units: {infos.Count} templates, {infos.Values.Count(i => i.HasModel)} with a model");
		}

		public static IEnumerable<string> Ids { get { EnsureLoaded(); return infos.Keys; } }
		public static IEnumerable<Info> All { get { EnsureLoaded(); return infos.Values; } }

		/// What the game knows about a unit, or null.
		public static Info Get(string id) { EnsureLoaded(); return id != null && infos.TryGetValue(id, out var i) ? i : null; }

		/// A unit's model. Error says why there is none.
		public static Model GetModel(string id)
		{
			if (models.TryGetValue(id, out var m)) return m;
			m = new Model();
			try { Load(id, m); }
			catch (Exception e) { m.Error = e.Message; }
			if (m.Error != null) Debug.LogWarning($"Unit {id}: {m.Error}");
			return models[id] = m;
		}

		static void Load(string id, Model m)
		{
			var prefab = SanGamedata.LoadGameAsset<GameObject>(ModelPath(id));
			if (prefab == null) { m.Error = "the game has no model for it"; return; }
			var instance = UnityEngine.Object.Instantiate(prefab);
			try
			{
				instance.hideFlags = HideFlags.HideAndDontSave;
				var skin = instance.GetComponentInChildren<SkinnedMeshRenderer>(true);
				if (skin != null && skin.sharedMesh != null)
				{
					var posed = new Mesh();
					skin.BakeMesh(posed, true);
					var mesh = new Mesh { name = id, indexFormat = posed.indexFormat, hideFlags = HideFlags.HideAndDontSave };
					mesh.CombineMeshes(new[] { new CombineInstance { mesh = posed, transform = skin.transform.localToWorldMatrix } }, true, true);
					UnityEngine.Object.DestroyImmediate(posed);
					mesh.RecalculateBounds();
					m.Mesh = mesh;
					m.Bounds = mesh.bounds;
				}
				else
				{
					var filter = instance.GetComponentInChildren<MeshFilter>(true);
					if (filter == null || filter.sharedMesh == null) { m.Error = "its model has no mesh"; return; }
					m.Mesh = filter.sharedMesh;
					m.Local = filter.transform.localToWorldMatrix;
					m.Bounds = GeometryUtility.CalculateBounds(new[] { m.Mesh.bounds.min, m.Mesh.bounds.max }, m.Local);
				}
			}
			finally { UnityEngine.Object.DestroyImmediate(instance); }

			var material = SanGamedata.LoadGameAsset<Material>(MaterialPath(id));
			if (material != null && material.shader != null && material.shader.isSupported && !material.shader.name.StartsWith("Hidden/")) { m.Material = material; return; }
			m.Material = new Material(Shader.Find("Sanctuary/Prop")) { enableInstancing = true, name = id };
			m.Material.SetColor("_Color", new Color(0.42f, 0.40f, 0.37f));
		}
	}
}
