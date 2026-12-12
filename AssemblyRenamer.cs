using System;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace AutoModLoader
{
    // Gives a DLL a unique assembly name in memory so Mono loads it as a brand-new assembly.
    // Without this, Mono sees "MyPuckMod" is already loaded and returns the old copy.
    // Uses Mono.Cecil, which the game already ships in its Managed folder.
    internal static class AssemblyRenamer
    {
        public static byte[] Rename(byte[] dllBytes, byte[] pdbBytes, string dllFolder,
            out string originalName, out string uniqueName, out byte[] newPdbBytes)
        {
            if (pdbBytes != null)
            {
                try
                {
                    return RenameCore(dllBytes, pdbBytes, dllFolder, out originalName, out uniqueName, out newPdbBytes);
                }
                catch (Exception e)
                {
                    // e.g. an old Windows-style PDB, or one that doesn't match the DLL. Load without line numbers.
                    Log.Warn("Couldn't use debug symbols (" + e.Message + "), loading without line numbers");
                }
            }
            return RenameCore(dllBytes, null, dllFolder, out originalName, out uniqueName, out newPdbBytes);
        }

        static byte[] RenameCore(byte[] dllBytes, byte[] pdbBytes, string dllFolder,
            out string originalName, out string uniqueName, out byte[] newPdbBytes)
        {
            newPdbBytes = null;

            using (var resolver = new DefaultAssemblyResolver())
            {
                // Where Cecil may look if it needs to inspect a referenced DLL while writing
                if (!string.IsNullOrEmpty(dllFolder)) resolver.AddSearchDirectory(dllFolder);
                string gameManaged = Path.GetDirectoryName(typeof(IPuckPlugin).Assembly.Location);
                if (!string.IsNullOrEmpty(gameManaged)) resolver.AddSearchDirectory(gameManaged);

                var readerParams = new ReaderParameters
                {
                    InMemory = true,
                    AssemblyResolver = resolver
                };
                if (pdbBytes != null)
                {
                    readerParams.ReadSymbols = true;
                    readerParams.SymbolStream = new MemoryStream(pdbBytes);
                    readerParams.SymbolReaderProvider = new PortablePdbReaderProvider();
                }

                using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(dllBytes), readerParams))
                {
                    originalName = assembly.Name.Name;
                    uniqueName = originalName + "-hot" + DateTime.UtcNow.Ticks;
                    assembly.Name.Name = uniqueName;

                    var writerParams = new WriterParameters();
                    MemoryStream pdbOut = null;
                    if (pdbBytes != null)
                    {
                        pdbOut = new MemoryStream();
                        writerParams.WriteSymbols = true;
                        writerParams.SymbolStream = pdbOut;
                        writerParams.SymbolWriterProvider = new PortablePdbWriterProvider();
                    }

                    var dllOut = new MemoryStream();
                    assembly.Write(dllOut, writerParams);
                    if (pdbOut != null) newPdbBytes = pdbOut.ToArray();
                    return dllOut.ToArray();
                }
            }
        }
    }
}
