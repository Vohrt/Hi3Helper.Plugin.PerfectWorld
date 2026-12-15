using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;

namespace Hi3Helper.Plugin.ToF;

public partial class Exports : SharedStaticV1Ext<Exports>
{
    static Exports()
    {
        Load<TofPlugin>(PluginVersion.Value);
        RegisterIntegrityExports();
    }

    [UnmanagedCallersOnly(EntryPoint = "TryGetApiExport", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int TryGetApiExport(char* exportName, void** delegateP)
    {
        return TryGetApiExportPointer(exportName, delegateP);
    }
}
