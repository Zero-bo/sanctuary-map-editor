// What a map's Lua places when a match starts. The game runs two optional
// files for a map (common/mapUtils.lua), found by the .sanmap's file name:
//   lua/maps/<map>/<map>_data.lua   unit groups, extra markers and areas
//   lua/maps/<map>/script.lua       run once at the start: towns, defences...
// Both are run here, by the game's own Lua (SanctuaryLua), against stand-ins
// that record every CreateUnit, CreateProp and CreateWreckage
// (Resources/Sanctuary/mapScriptHost.txt, which also keeps the script away
// from files and stops endless loops). So loops, mirrored placement and
// helper functions all come out as they would in game. What a script does
// later (after a Wait, on an event) isn't followed.
//
// The files are looked for beside the open map first (a map pack laid out as
// engine/Sanctuary_Data/Maps and engine/lua), then in the installed game.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Sanctuary.MapFormat;
using UnityEngine;

namespace Sanctuary
{
	public static class SanctuaryMapScript
	{
		public enum Kind { Unit, Prop, Group }

		public sealed class Army
		{
			public string Name;
			public int ColorId;
			/// "player", "enemy", "ally", "neutral" or "unset", towards the players.
			public string Relation;
		}

		public sealed class Placed
		{
			public Kind Kind;
			public string Id;
			/// Metres. Height 0 is "on the ground", as CreateUnit has it.
			public Vector3 Position;
			public Quaternion Rotation = Quaternion.identity;
			public Army Army; // null for props and stored groups
			public string Group;
		}

		public sealed class Result
		{
			public bool HasScript, HasData;
			public readonly List<Army> Armies = new List<Army>();
			public readonly List<Placed> Placed = new List<Placed>();
			public readonly List<string> Files = new List<string>();
			public readonly List<string> Errors = new List<string>(), Warnings = new List<string>();
			public readonly List<Color> ArmyColors = new List<Color>();
			/// Parts of the script that were waiting for later in the match.
			public int Waiting;
		}

		/// Folders holding the game's Lua for the open map, first match wins.
		public static List<string> Roots()
		{
			var roots = new List<string>();
			void Add(string d)
			{
				if (d == null || !Directory.Exists(d)) return;
				d = Path.GetFullPath(d).Replace('\\', '/').TrimEnd('/');
				if (!roots.Contains(d, StringComparer.OrdinalIgnoreCase)) roots.Add(d);
			}
			string engine = MapEngineDir();
			if (engine != null) Add(Path.Combine(engine, "lua"));
			if (SanctuaryPaths.EngineDir != null) Add(Path.Combine(SanctuaryPaths.EngineDir, "lua"));
			return roots;
		}

		/// The folder playing the part of the game's "engine" for the open map
		/// (<engine>/Sanctuary_Data/Maps/<map>), or null when it isn't in one.
		public static string MapEngineDir()
		{
			var map = SanctuaryMapLoader.Folder?.Directory;
			if (map == null) return null;
			var maps = Directory.GetParent(Path.GetFullPath(map));
			if (maps == null || !maps.Name.Equals("Maps", StringComparison.OrdinalIgnoreCase)) return null;
			if (maps.Parent == null || !maps.Parent.Name.Equals("Sanctuary_Data", StringComparison.OrdinalIgnoreCase)) return null;
			return maps.Parent.Parent?.FullName;
		}

		/// The files that decide the result, and when they last changed; the
		/// text changes when a script is edited, added or removed.
		public static string Stamp()
		{
			var name = SanctuaryMapLoader.Folder?.FolderName;
			if (name == null) return "";
			var b = new StringBuilder();
			foreach (var root in Roots())
			{
				string dir = root + "/maps/" + name;
				try
				{
					if (!Directory.Exists(dir)) continue;
					foreach (var f in Directory.GetFiles(dir, "*.lua")) b.Append(f).Append(File.GetLastWriteTimeUtc(f).Ticks).Append(';');
				}
				catch (IOException) { }
			}
			return b.ToString();
		}

		/// Runs the open map's Lua. Never throws: what went wrong is in Errors.
		public static Result Run()
		{
			var r = new Result();
			var folder = SanctuaryMapLoader.Folder;
			if (folder == null) return r;
			var roots = Roots();
			string name = folder.FolderName;
			if (!roots.Any(x => File.Exists($"{x}/maps/{name}/script.lua") || File.Exists($"{x}/maps/{name}/{name}_data.lua"))) return r;
			var host = Resources.Load<TextAsset>("Sanctuary/mapScriptHost");
			if (host == null) { r.Errors.Add("the editor's script host is missing"); return r; }
			try { Parse(SanctuaryLua.Run("local CFG = " + Config(folder, roots) + "\n" + host.text, "map script host"), r); }
			catch (Exception e) { r.Errors.Add(e.Message); }
			return r;
		}

		static string Config(SanMapFolder folder, List<string> roots)
		{
			var b = new StringBuilder("{name=").Append(SanctuaryLua.Quote(folder.FolderName))
				.Append(",size=").Append(SanctuaryMapLoader.Size.ToString(CultureInfo.InvariantCulture)).Append(",roots={");
			foreach (var x in roots) b.Append(SanctuaryLua.Quote(x)).Append(',');
			b.Append("},armies={");
			foreach (var a in folder.Map.ArmyNames) b.Append(SanctuaryLua.Quote(a)).Append(',');
			b.Append("},units={");
			foreach (var id in SanctuaryUnitCatalog.Ids) b.Append(SanctuaryLua.Quote(id)).Append(',');
			b.Append("},map={");
			foreach (var key in new[] { "areas", "markers", "chains", "armies" })
			{
				b.Append(key).Append('=');
				var v = folder.Map.Json[key];
				if (v == null || v.Type == JTokenType.Null) b.Append("{}"); else Literal(v, b);
				b.Append(',');
			}
			return b.Append("}}").ToString();
		}

		/// JSON as a Lua table, as the game's json.lua reads it.
		static void Literal(JToken v, StringBuilder b)
		{
			switch (v.Type)
			{
				case JTokenType.Object:
					b.Append('{');
					foreach (var p in ((JObject)v).Properties())
					{
						b.Append('[').Append(SanctuaryLua.Quote(p.Name)).Append("]=");
						Literal(p.Value, b);
						b.Append(',');
					}
					b.Append('}');
					break;
				case JTokenType.Array:
					b.Append('{');
					foreach (var i in (JArray)v) { Literal(i, b); b.Append(','); }
					b.Append('}');
					break;
				case JTokenType.Integer: case JTokenType.Float:
					double d = (double)v;
					b.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : "(" + d.ToString("R", CultureInfo.InvariantCulture) + ")");
					break;
				case JTokenType.Boolean: b.Append((bool)v ? "true" : "false"); break;
				case JTokenType.Null: case JTokenType.Undefined: b.Append("nil"); break;
				default: b.Append(SanctuaryLua.Quote((string)v)); break;
			}
		}

		static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

		static void Parse(string text, Result r)
		{
			// Units come after the armies they name.
			foreach (var line in (text ?? "").Split('\n'))
			{
				var p = line.Split('\t');
				switch (p[0])
				{
					case "A":
						double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double colour);
						r.Armies.Add(new Army { Name = p[2], ColorId = (int)colour, Relation = p[4] });
						break;
					case "U": case "P": case "G":
						int army = int.Parse(p[9], CultureInfo.InvariantCulture);
						var q = new Quaternion(F(p[5]), F(p[6]), F(p[7]), F(p[8]));
						r.Placed.Add(new Placed
						{
							Kind = p[0] == "U" ? Kind.Unit : p[0] == "P" ? Kind.Prop : Kind.Group,
							Id = p[1], Position = new Vector3(F(p[2]), F(p[3]), F(p[4])),
							Rotation = Quaternion.Dot(q, q) < 1e-6f ? Quaternion.identity : q.normalized,
							Army = army > 0 && army <= r.Armies.Count ? r.Armies[army - 1] : null,
							Group = p[10],
						});
						break;
					case "C": r.ArmyColors.Add(new Color(F(p[1]), F(p[2]), F(p[3]))); break;
					case "F": r.Files.Add(p[1]); break;
					case "E": r.Errors.Add(p[1]); break;
					case "W": r.Warnings.Add(p[1]); break;
					case "S": r.HasScript = p[1] == "1"; r.HasData = p[2] == "1"; r.Waiting = int.Parse(p[3], CultureInfo.InvariantCulture); break;
				}
			}
		}
	}
}
