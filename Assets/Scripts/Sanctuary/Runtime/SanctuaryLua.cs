// Runs a piece of Lua in the game's own lua51.dll (LuaJIT, in the install's
// Sanctuary_Data/Plugins/x86_64) and returns the string it ends with. A fresh
// state each time, closed again afterwards. The DLL is loaded from the
// install, so the editor ships no Lua of its own and follows the game's.
//
// Nothing here limits what the code may do: code from a map goes through the
// host text of SanctuaryMapScript, which does.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Sanctuary
{
	public static class SanctuaryLua
	{
		[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
		[DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)] static extern IntPtr GetProcAddress(IntPtr module, string name);

		[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr NewState();
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void OnState(IntPtr L);
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int LoadBufferX(IntPtr L, byte[] text, UIntPtr size, byte[] name, byte[] mode);
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PCall(IntPtr L, int args, int results, int errorHandler);
		[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr ToLString(IntPtr L, int index, out UIntPtr length);

		static bool ready;
		static NewState newState;
		static OnState openLibs, close;
		static LoadBufferX loadBuffer;
		static PCall pcall;
		static ToLString toString;

		static T Function<T>(IntPtr module, string name) where T : Delegate
		{
			var p = GetProcAddress(module, name);
			if (p == IntPtr.Zero) throw new Exception("the game's lua51.dll has no " + name);
			return Marshal.GetDelegateForFunctionPointer<T>(p);
		}

		static void Prepare()
		{
			if (ready) return;
			if (Environment.OSVersion.Platform != PlatformID.Win32NT) throw new Exception("map scripts can only be read on Windows");
			if (SanctuaryPaths.EngineDir == null) throw new Exception("the game was not found; set its folder in Edit > Preferences");
			string dll = Path.GetFullPath(Path.Combine(SanctuaryPaths.EngineDir, "Sanctuary_Data", "Plugins", "x86_64", "lua51.dll"));
			if (!File.Exists(dll)) throw new Exception("the game's lua51.dll was not found");
			var m = LoadLibraryW(dll);
			if (m == IntPtr.Zero) throw new Exception("the game's lua51.dll could not be loaded (error " + Marshal.GetLastWin32Error() + ")");
			newState = Function<NewState>(m, "luaL_newstate");
			openLibs = Function<OnState>(m, "luaL_openlibs");
			close = Function<OnState>(m, "lua_close");
			loadBuffer = Function<LoadBufferX>(m, "luaL_loadbufferx");
			pcall = Function<PCall>(m, "lua_pcall");
			toString = Function<ToLString>(m, "lua_tolstring");
			ready = true;
		}

		static string Top(IntPtr L)
		{
			var p = toString(L, -1, out var length);
			if (p == IntPtr.Zero) return null;
			var bytes = new byte[(int)length];
			Marshal.Copy(p, bytes, 0, bytes.Length);
			return Encoding.UTF8.GetString(bytes);
		}

		/// Runs `code` (text, never bytecode) and returns the string it
		/// returns. Throws with Lua's message when it fails.
		public static string Run(string code, string name)
		{
			Prepare();
			var L = newState();
			if (L == IntPtr.Zero) throw new Exception("no memory for Lua");
			try
			{
				openLibs(L);
				var text = Encoding.UTF8.GetBytes(code);
				if (loadBuffer(L, text, (UIntPtr)text.Length, Encoding.UTF8.GetBytes("=" + name + "\0"), Encoding.ASCII.GetBytes("t\0")) != 0
					|| pcall(L, 0, 1, 0) != 0)
					throw new Exception(Top(L) ?? "unknown Lua error");
				return Top(L);
			}
			finally { close(L); }
		}

		/// `s` as a Lua string literal.
		public static string Quote(string s)
		{
			var b = new StringBuilder("\"");
			foreach (byte c in Encoding.UTF8.GetBytes(s ?? ""))
				if (c < 32 || c > 126 || c == '"' || c == '\\') b.Append('\\').Append(((int)c).ToString("000"));
				else b.Append((char)c);
			return b.Append('"').ToString();
		}
	}
}
