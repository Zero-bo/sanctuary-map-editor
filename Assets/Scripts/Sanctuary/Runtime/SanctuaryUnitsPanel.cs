// The Units panel (IMGUI, built at runtime), for looking, not editing:
//   This map    what the map's Lua places at the start of a match, by army;
//               click a row to go to each one in turn
//   All units   every unit in the game, with its size and whether the game's
//               own list calls it finished
//   Textures    the ground textures of the game and of maps' own content
//               folders, with the path a map or script names them by
// With the panel open, pointing at a placed unit on the map names it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Sanctuary
{
	public class SanctuaryUnitsPanel : MonoBehaviour
	{
		static SanctuaryUnitsPanel current;
		static readonly string[] Tabs = { "This map", "All units", "Textures" };
		static readonly string[] Factions = { "EDA", "Chosen", "Guard", "Other" }, Groups = { "Buildings", "Land", "Air", "Naval" };
		static readonly string[] Slots = { "Albedo", "Normal", "Mask" };

		bool open, overUi;
		int tab, faction, unitGroup, slot;
		string pickedUnit, pickedTexture, textureGroup, copied;
		Vector2 mapScroll, unitScroll, textureScroll;
		Rect window = new Rect(SanctuaryTheme.Rail + SanctuaryTheme.Inspector + 16, 50, 400, 700);

		// "This map": one row per army and unit type
		sealed class Row { public SanctuaryMapScript.Army Army; public string Id, Name; public SanctuaryMapScript.Kind Kind; public List<SanctuaryMapScript.Placed> Units; public int Next; }
		readonly List<(string title, string note, SanctuaryMapScript.Army army, List<Row> rows)> sections = new List<(string, string, SanctuaryMapScript.Army, List<Row>)>();
		int sectionsVersion = -1;
		SanctuaryMapScript.Placed selected, hovered;
		SanctuaryOutline ring, hoverRing;

		SortedDictionary<string, List<string>> textures;
		readonly Dictionary<string, Texture2D> thumbs = new Dictionary<string, Texture2D>();
		int thumbFrame;

		public static void Ensure()
		{
			if (current != null) return;
			current = new GameObject("SanctuaryUnitsPanel").AddComponent<SanctuaryUnitsPanel>();
			// -openunits [0-2]: open on a tab (for screenshots)
			var args = Environment.GetCommandLineArgs();
			int i = Array.IndexOf(args, "-openunits");
			if (i < 0) return;
			current.Open();
			if (i + 1 < args.Length && int.TryParse(args[i + 1], out int t)) current.tab = Mathf.Clamp(t, 0, Tabs.Length - 1);
		}

		public static bool IsOpen => current != null && current.open;

		/// Opens or closes the window (the rail's Units button).
		public static void Toggle()
		{
			if (current == null || !SanctuaryMapLoader.IsActive) return;
			if (!current.open) { current.Open(); return; }
			current.open = false;
			current.Deselect();
		}

		/// The terrain and texture brushes act on every click over the map, so
		/// opening the panel moves the editor to the Map tab, which has none.
		/// Picking a brush afterwards is the user's choice and stays on.
		void Open()
		{
			open = true;
			var edit = MapLuaParser.Current?.EditMenu;
			if (edit != null && edit.GetCategoryId() != 0) edit.ButtonFunction("Map");
		}

		public static void Close()
		{
			if (current == null) return;
			current.open = false;
			current.textures = null; // the next map may bring its own
			current.Deselect();
		}

		void Deselect() { selected = hovered = null; ring?.Hide(); hoverRing?.Hide(); }

		void Awake() => SanctuaryPointer.Register(g => this != null && open && SanctuaryMapLoader.IsActive && window.Contains(g));

		void OnGUI()
		{
			if (!open || !SanctuaryMapLoader.IsActive) return;
			GUI.skin = SanctuaryTheme.Skin;
			if (hovered != null && !overUi) HoverLabel();
			window.height = Mathf.Min(700, Screen.height - SanctuaryTheme.TopBar - SanctuaryTheme.StatusBar - 24);
			window.x = Mathf.Clamp(window.x, 0, Screen.width - window.width);
			window.y = Mathf.Clamp(window.y, SanctuaryTheme.TopBar, Screen.height - 60);
			SanctuaryTheme.WindowShadow(window);
			window = GUI.Window(0x5AA1, window, Draw, "Units  " + Dim($"{SanctuaryUnits.Count:n0} on this map"));
		}

		void HoverLabel()
		{
			var g = SanctuaryPointer.Gui;
			string text = NameOf(hovered) + "\n" + Dim($"{hovered.Id}  ·  {hovered.Army?.Name ?? hovered.Group}");
			var style = new GUIStyle(SanctuaryTheme.Style("caption")) { richText = true, wordWrap = false };
			style.normal.textColor = SanctuaryTheme.Ink(SanctuaryTheme.Text);
			var size = style.CalcSize(new GUIContent(text));
			var r = new Rect(g.x + 18, g.y + 12, size.x + 16, size.y + 8);
			SanctuaryTheme.Fill(r, SanctuaryTheme.Panel, 6);
			GUI.Label(new Rect(r.x + 8, r.y + 4, size.x, size.y), text, style);
		}

		void Draw(int id)
		{
			if (SanctuaryTheme.CloseButton(window)) { open = false; Deselect(); return; }
			tab = SanctuaryTheme.Segmented(tab, Tabs);
			GUILayout.Space(4);
			if (tab == 0) DrawMap(); else if (tab == 1) DrawUnits(); else DrawTextures();
			GUI.DragWindow();
		}

		/// Rich text in the theme's grey, as bright as a style's text colour comes out.
		static string Dim(string text) => $"<color=#{ColorUtility.ToHtmlStringRGB(SanctuaryTheme.Ink(SanctuaryTheme.Text3))}>{text}</color>";

		static void Caption(string text) => GUILayout.Label(text, SanctuaryTheme.Style("caption"));

		static void Note(string text, Color colour)
		{
			var s = new GUIStyle(SanctuaryTheme.Style("caption"));
			s.normal.textColor = SanctuaryTheme.Ink(colour);
			GUILayout.Label(text, s);
		}

		static string NameOf(SanctuaryMapScript.Placed p) => SanctuaryUnitCatalog.Get(p.Id)?.Name ?? p.Id;

		// ---- this map -----------------------------------------------------------

		void Sections()
		{
			if (sectionsVersion == SanctuaryUnits.Version) return;
			sectionsVersion = SanctuaryUnits.Version;
			sections.Clear();
			Deselect();
			var r = SanctuaryUnits.Result;
			List<Row> Rows(IEnumerable<SanctuaryMapScript.Placed> units) => units.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
				.Select(g => new Row { Id = g.Key, Name = NameOf(g.First()), Army = g.First().Army, Kind = g.First().Kind, Units = g.ToList() })
				.OrderByDescending(x => x.Units.Count).ThenBy(x => x.Name).ToList();
			foreach (var a in r.Armies)
			{
				var rows = Rows(r.Placed.Where(p => p.Army == a));
				if (rows.Count == 0) continue;
				string note = a.Relation == "enemy" ? "hostile to players" : a.Relation == "ally" ? "allied to players" : a.Relation == "neutral" ? "neutral" : a.Relation == "player" ? "a player's army" : "";
				sections.Add((a.Name, note, a, rows));
			}
			var props = Rows(r.Placed.Where(p => p.Kind == SanctuaryMapScript.Kind.Prop));
			if (props.Count > 0) sections.Add(("Props and wrecks", "", null, props));
			foreach (var g in r.Placed.Where(p => p.Kind == SanctuaryMapScript.Kind.Group).GroupBy(p => p.Group).OrderBy(g => g.Key))
				sections.Add((g.Key, "stored group, not placed by a script", null, Rows(g)));
		}

		void DrawMap()
		{
			Sections();
			SanctuaryUnits.Visible = GUILayout.Toggle(SanctuaryUnits.Visible, "Show buildings and units on the map");
			if (SanctuaryUnits.GroupCount > 0)
				SanctuaryUnits.ShowGroups = GUILayout.Toggle(SanctuaryUnits.ShowGroups, $"Also units stored in the map's data ({SanctuaryUnits.GroupCount:n0})");
			var r = SanctuaryUnits.Result;
			string map = SanctuaryMapLoader.Folder.FolderName;
			if (!r.HasScript && !r.HasData && r.Errors.Count == 0)
			{
				GUILayout.Space(6);
				Caption($"This map has no script. The game would run:\nlua/maps/{map}/script.lua");
				return;
			}
			var own = r.Files.Where(f => f.IndexOf("/maps/", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
			foreach (var f in own) Caption(Short(f));
			foreach (var e in r.Errors.Take(4)) Note(e, SanctuaryTheme.Danger);
			foreach (var w in r.Warnings.Take(4)) Note(w, SanctuaryTheme.Accent);
			if (r.Waiting > 0) Caption("The script does more later in the match. That isn't shown.");
			if (sections.Count == 0) Caption("Nothing is placed at the start of a match.");

			mapScroll = GUILayout.BeginScrollView(mapScroll);
			foreach (var (title, note, army, rows) in sections)
			{
				if (rows[0].Kind == SanctuaryMapScript.Kind.Group && !SanctuaryUnits.ShowGroups) continue;
				var head = GUILayoutUtility.GetRect(10, 26, GUILayout.ExpandWidth(true));
				// The army's number is linear light; the swatch wants the screen colour.
				var c = SanctuaryUnits.ArmyColour(army).gamma; c.a = 1;
				SanctuaryTheme.Fill(new Rect(head.x + 2, head.y + 9, 10, 10), c, 3);
				var h = new GUIStyle(SanctuaryTheme.Style("caption")) { richText = true, wordWrap = false, fontSize = 12 };
				h.normal.textColor = SanctuaryTheme.Ink(SanctuaryTheme.Text);
				GUI.Label(new Rect(head.x + 18, head.y + 4, head.width - 20, 20), title + "  " + Dim(rows.Sum(x => x.Units.Count) + (note.Length > 0 ? "  ·  " + note : "")), h);
				foreach (var row in rows) DrawRow(row);
				GUILayout.Space(4);
			}
			GUILayout.EndScrollView();
			Caption("Click a row to go to each one. Changes to the script show here when you save it. In game, heights and turned turrets can differ a little.");
			GUILayout.BeginHorizontal();
			if (GUILayout.Button("Read again")) SanctuaryUnits.Load();
			if (own.Count > 0 && GUILayout.Button("Open script folder")) Application.OpenURL("file:///" + Path.GetDirectoryName(own[own.Count - 1]).Replace('\\', '/'));
			GUILayout.EndHorizontal();
		}

		static string Short(string file)
		{
			int i = file.IndexOf("/lua/maps/", StringComparison.OrdinalIgnoreCase);
			bool game = SanctuaryPaths.EngineDir != null && file.StartsWith(Path.GetFullPath(SanctuaryPaths.EngineDir).Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
			return (game ? "In the game: " : "Beside the map: ") + (i < 0 ? file : file.Substring(i + 1));
		}

		void DrawRow(Row row)
		{
			var r = GUILayoutUtility.GetRect(10, 44, GUILayout.ExpandWidth(true));
			r.height -= 3;
			bool on = selected != null && row.Units.Contains(selected);
			if (Event.current.type == EventType.Repaint)
			{
				bool hover = r.Contains(Event.current.mousePosition);
				SanctuaryTheme.Fill(r, on ? SanctuaryTheme.AccentDim : hover ? SanctuaryTheme.Hover : SanctuaryTheme.Raised, 6);
				if (r.yMax >= mapScroll.y - 50 && r.y <= mapScroll.y + 800)
				{
					var tex = SanctuaryPropPreview.Get(SanctuaryPropPreview.UnitKey(row.Id));
					if (tex != null) GUI.DrawTexture(new Rect(r.x + 3, r.y + 3, 35, 35), tex, ScaleMode.ScaleToFit, false);
				}
				var info = SanctuaryUnitCatalog.Get(row.Id);
				var s = new GUIStyle(SanctuaryTheme.Style("caption")) { wordWrap = false, clipping = TextClipping.Clip, fontSize = 12 };
				s.normal.textColor = SanctuaryTheme.Ink(on ? SanctuaryTheme.Accent : SanctuaryTheme.Text);
				GUI.Label(new Rect(r.x + 44, r.y + 3, r.width - 90, 18), row.Name, s);
				s.fontSize = 11;
				bool bad = row.Kind != SanctuaryMapScript.Kind.Prop && (info == null || !info.Usable);
				s.normal.textColor = SanctuaryTheme.Ink(bad ? SanctuaryTheme.Accent : SanctuaryTheme.Text3);
				string status = row.Kind == SanctuaryMapScript.Kind.Prop ? "" : info == null ? "  ·  not a unit in this game" : bad ? "  ·  " + info.Status : "";
				GUI.Label(new Rect(r.x + 44, r.y + 20, r.width - 90, 18), row.Id + status, s);
				var n = new GUIStyle(SanctuaryTheme.Style("value"));
				GUI.Label(new Rect(r.xMax - 60, r.y + 10, 52, 20), row.Units.Count.ToString(), n);
			}
			if (!GUI.Button(r, GUIContent.none, GUIStyle.none)) return;
			selected = row.Units[row.Next % row.Units.Count];
			row.Next = (row.Next + 1) % row.Units.Count;
			GoTo(selected);
		}

		static void GoTo(SanctuaryMapScript.Placed p)
		{
			float size = SanctuaryMapLoader.Size;
			float y = (float)SanctuaryProps.GroundAt(p.Position.x, p.Position.z);
			CameraControler.FocusCamera(new Vector3(p.Position.x, y, p.Position.z - size) / 10f, CameraControler.Current.Pivot.localRotation, Mathf.Max(4f, SanctuaryUnits.Radius(p.Id) * 1.6f));
		}

		// ---- all units ------------------------------------------------------------

		void DrawUnits()
		{
			faction = Mathf.Max(0, SanctuaryTheme.Segmented(faction, Factions));
			GUILayout.Space(4);
			unitGroup = Mathf.Max(0, SanctuaryTheme.Segmented(unitGroup, Groups));
			GUILayout.Space(4);
			var list = SanctuaryUnitCatalog.All.Where(i => i.HasModel && i.Faction == Factions[faction] && i.Group == Groups[unitGroup]).OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
			Grid(list.Select(i => i.Id).ToList(), ref unitScroll, ref pickedUnit, id => id,
				id => SanctuaryPropPreview.Get(SanctuaryPropPreview.UnitKey(id)), id => SanctuaryPropPreview.Failed(SanctuaryPropPreview.UnitKey(id)),
				id => SanctuaryUnitCatalog.Get(id)?.Usable == false);
			SanctuaryTheme.Divider(4);
			var info = SanctuaryUnitCatalog.Get(pickedUnit);
			if (info == null) { Caption("Pick a unit. Orange names aren't finished in the game."); return; }
			GUILayout.Label(info.Name);
			var b = SanctuaryUnitCatalog.GetModel(info.Id).Bounds;
			Caption($"{info.Id}  ·  {b.size.x:0.0} x {b.size.z:0.0} m, {Mathf.Max(0, b.max.y):0.0} m tall{(info.OnWater ? "  ·  on water" : "")}");
			if (info.Status == null) Caption("Not in the game's status list.");
			else Note(info.Usable ? "The game's list says it's finished." : "The game's list says: " + info.Status, info.Usable ? SanctuaryTheme.Good : SanctuaryTheme.Accent);
			CopyButton("Copy id", info.Id);
		}

		// ---- textures -------------------------------------------------------------

		void FindTextures()
		{
			textures = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			foreach (var stem in SanGamedata.Stems())
			{
				if (!stem.EndsWith("_albedo", StringComparison.OrdinalIgnoreCase)) continue;
				string path = SanGamedata.TexturePath(stem);
				if (path == null) continue;
				string content = SanGamedata.ContentOf(path), group;
				var parts = stem.Split('/');
				if (content != null && content != "sanctuary") group = "Own: " + content;
				else if (parts.Length >= 4 && parts[2].Equals("Stratum", StringComparison.OrdinalIgnoreCase)) group = parts[1].Replace('_', ' ');
				else continue;
				if (!textures.TryGetValue(group, out var l)) textures[group] = l = new List<string>();
				l.Add(stem);
			}
			foreach (var l in textures.Values) l.Sort(StringComparer.OrdinalIgnoreCase);
			if (textureGroup == null || !textures.ContainsKey(textureGroup)) textureGroup = textures.Keys.FirstOrDefault(k => k.StartsWith("Own: ")) ?? textures.Keys.FirstOrDefault();
		}

		/// The path of a texture's albedo, normal or mask, or null.
		static string SlotPath(string stem, int slot)
		{
			string b = stem.Substring(0, stem.Length - "_albedo".Length);
			foreach (var suffix in slot == 0 ? new[] { "_albedo" } : slot == 1 ? new[] { "_normal", "_normals" } : new[] { "_mask", "_masks", "_mask_low" })
			{
				string p = SanGamedata.TexturePath(b + suffix);
				if (p != null) return p;
			}
			return null;
		}

		void DrawTextures()
		{
			if (textures == null) FindTextures();
			if (textures.Count == 0) { Caption("No textures found. Set the game's folder in Edit > Preferences."); return; }
			var groups = textures.Keys.ToArray();
			int g = SanctuaryTheme.Chips(Array.IndexOf(groups, textureGroup), groups, window.width - 40);
			if (g >= 0 && g < groups.Length) textureGroup = groups[g];
			slot = Mathf.Max(0, SanctuaryTheme.Segmented(slot, Slots));
			GUILayout.Space(4);
			Grid(textures[textureGroup], ref textureScroll, ref pickedTexture, s => Path.GetFileName(s).Replace("_albedo", ""),
				s => Thumb(SlotPath(s, slot)), s => SlotPath(s, slot) == null, s => false);
			SanctuaryTheme.Divider(4);
			string picked = pickedTexture == null ? null : SlotPath(pickedTexture, slot);
			if (picked == null) { Caption(pickedTexture == null ? "Pick a texture to see its path. To use one, open Textures on the left and click a layer's picture." : "This texture has none."); return; }
			Caption(picked);
			CopyButton("Copy path", picked);
		}

		/// One new thumbnail a frame, so opening a long list doesn't stall.
		Texture2D Thumb(string path)
		{
			if (path == null) return null;
			if (thumbs.TryGetValue(path, out var t)) return t;
			if (thumbFrame == Time.frameCount) return null;
			thumbFrame = Time.frameCount;
			var src = SanGamedata.LoadPreview(path, 128, 128);
			if (src == null) return thumbs[path] = null;
			// IMGUI writes what it samples straight to the screen, so an sRGB texture
			// comes out dark: the same bytes, marked linear, show as they are.
			t = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false, true);
			t.SetPixels32(src.GetPixels32());
			t.Apply(false, true);
			Destroy(src);
			return thumbs[path] = t;
		}

		// ---- shared -----------------------------------------------------------------

		void CopyButton(string label, string text)
		{
			if (GUILayout.Button(copied == text ? "Copied" : label)) { GUIUtility.systemCopyBuffer = text; copied = text; }
		}

		/// Thumbnails, three a row, name below. Fills the space left.
		void Grid(List<string> list, ref Vector2 scroll, ref string picked, Func<string, string> name, Func<string, Texture> image, Func<string, bool> none, Func<string, bool> warn)
		{
			const int cols = 3;
			float cell = (window.width - 44) / cols, rowH = cell + 16;
			scroll = GUILayout.BeginScrollView(scroll);
			bool repaint = Event.current.type == EventType.Repaint;
			var caption = new GUIStyle(SanctuaryTheme.Style("caption")) { alignment = TextAnchor.MiddleCenter, fontSize = 10, wordWrap = false, clipping = TextClipping.Clip };
			if (list.Count == 0) Caption("None.");
			for (int row = 0; row * cols < list.Count; row++)
			{
				var r = GUILayoutUtility.GetRect(cols * cell, rowH, GUILayout.ExpandWidth(false));
				for (int i = row * cols; i < Mathf.Min(list.Count, (row + 1) * cols); i++)
				{
					string item = list[i];
					var c = new Rect(r.x + (i - row * cols) * cell, r.y, cell - 4, rowH - 2);
					var img = new Rect(c.x + 3, c.y + 3, c.width - 6, c.width - 6);
					bool on = item == picked;
					if (repaint)
					{
						SanctuaryTheme.Fill(c, on ? SanctuaryTheme.AccentDim : c.Contains(Event.current.mousePosition) ? SanctuaryTheme.Hover : SanctuaryTheme.Raised, 6);
						if (on) SanctuaryTheme.Fill(new Rect(c.x, c.yMax - 2, c.width, 2), SanctuaryTheme.Accent);
						var tex = c.yMax >= scroll.y && c.y <= scroll.y + window.height ? image(item) : null;
						caption.normal.textColor = SanctuaryTheme.Ink(SanctuaryTheme.Text3);
						if (tex != null) GUI.DrawTexture(img, tex, ScaleMode.ScaleToFit, false);
						else GUI.Label(img, none(item) ? "none" : "…", caption);
						caption.normal.textColor = SanctuaryTheme.Ink(on || warn(item) ? SanctuaryTheme.Accent : SanctuaryTheme.Text2);
						GUI.Label(new Rect(c.x + 2, c.yMax - 16, c.width - 4, 14), name(item), caption);
					}
					if (GUI.Button(c, new GUIContent("", name(item)), GUIStyle.none)) picked = item;
				}
			}
			GUILayout.EndScrollView();
		}

		void Update()
		{
			var edit = MapLuaParser.Current?.EditMenu;
			if (edit == null || !SanctuaryMapLoader.IsActive) { ring?.Hide(); hoverRing?.Hide(); return; }
			if (ring == null)
			{
				ring = new SanctuaryOutline("selected unit", new Color(0.3f, 0.9f, 1f, 1f));
				hoverRing = new SanctuaryOutline("unit under the mouse", new Color(1f, 0.85f, 0.3f, 0.8f));
			}
			bool inside = open && window.Contains(SanctuaryPointer.Gui);
			if (inside) { edit.MauseOnGameplay = false; overUi = true; }
			else if (overUi) { overUi = false; edit.MauseOnGameplay = SanctuaryPointer.OverMap(); }

			hovered = open && !inside && edit.MauseOnGameplay && SanctuaryPropsPanel.MouseOnMap(out var at) ? SanctuaryUnits.Pick(at.x, at.y) : null;
			Ring(hoverRing, hovered != selected ? hovered : null);
			Ring(ring, open ? selected : null);
		}

		static void Ring(SanctuaryOutline o, SanctuaryMapScript.Placed p)
		{
			if (p == null || !SanctuaryUnits.Shows(p)) o.Hide();
			else o.Circle(p.Position.x, p.Position.z, SanctuaryUnits.Radius(p.Id) * 1.3f);
		}

		void OnDestroy() { foreach (var t in thumbs.Values) if (t != null) Destroy(t); }
	}
}