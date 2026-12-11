using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace HeadlessServer;

internal static class MacGameAssemblies
{
    internal static void CheckVersion(string assemblyPath)
    {
        var assembly = AssemblyName.GetAssemblyName(assemblyPath);
        if (assembly.Name != "Stardew Valley" || assembly.Version != new Version(1, 6, 15, 24356))
            throw new NotSupportedException($"This build requires Stardew Valley 1.6.15.24356. Found {assembly.Name} {assembly.Version}.");
    }

    // The Mac 1.6.15 build contains pure IL in AMD64-labelled PE images. CoreCLR on
    // ARM64 checks the machine before JIT compilation. Adapt only unsigned IL-only
    // images from the local game directory; leave the installed files untouched.
    internal static void Register()
    {
        string path = Environment.GetEnvironmentVariable("VALLEY_GAME_PATH")
            ?? throw new InvalidOperationException("Set VALLEY_GAME_PATH to the game's Contents/MacOS folder.");
        CheckVersion(Path.Combine(path, "Stardew Valley.dll"));

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name is not ("Stardew Valley" or "StardewValley.GameData" or "MonoGame.Framework"
                or "Lidgren.Network" or "xTile" or "System.Data.HashFunction.Core"
                or "System.Data.HashFunction.Interfaces" or "System.Data.HashFunction.xxHash"
                or "GalaxyCSharp" or "Steamworks.NET" or "BmFont"))
                return null;
            string file = Path.Combine(path, name.Name + ".dll");
            using var stream = new MemoryStream(File.ReadAllBytes(file));
            using (var reader = new PEReader(stream, PEStreamOptions.LeaveOpen))
            {
                var headers = reader.PEHeaders;
                if (headers.CoffHeader.Machine == Machine.Amd64)
                {
                    var clr = headers.CorHeader;
                    if (clr == null || (clr.Flags & CorFlags.ILOnly) == 0
                        || (clr.Flags & (CorFlags.StrongNameSigned | CorFlags.NativeEntryPoint | CorFlags.Requires32Bit)) != 0
                        || clr.ManagedNativeHeaderDirectory.Size != 0 || clr.VtableFixupsDirectory.Size != 0)
                        throw new BadImageFormatException($"Expected unsigned IL-only assembly: {name.Name}");
                    stream.Position = headers.CoffHeaderStartOffset;
                    Span<byte> machine = stackalloc byte[2];
                    BinaryPrimitives.WriteUInt16LittleEndian(machine, (ushort)Machine.Arm64);
                    stream.Write(machine);
                }
            }
            stream.Position = 0;
            return context.LoadFromStream(stream);
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            name.Contains("lwjgl_lz4", StringComparison.OrdinalIgnoreCase)
                ? NativeLibrary.Load(Path.Combine(path, "liblwjgl_lz4.dylib")) : IntPtr.Zero;
    }
}
