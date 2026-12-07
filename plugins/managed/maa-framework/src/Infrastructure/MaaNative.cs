using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text;

namespace NexusPipeline.Extensions.MaaFramework;

internal sealed class MaaNative : IDisposable
{
    private nint _module;
    private nint _imageControllerModule;

    private MaaNative(nint module, nint controller)
    {
        _module = module; _imageControllerModule = controller;
        MaaVersion = Export<MaaVersionCall>(module, nameof(MaaVersion));
        MaaGlobalSetOption = Export<MaaSetGlobalOptionCall>(module, nameof(MaaGlobalSetOption));
        MaaResourceStatus = Export<MaaResourceWaitCall>(module, nameof(MaaResourceStatus));
        MaaResourceLoaded = Export<MaaTaskerRunningCall>(module, nameof(MaaResourceLoaded));
        MaaControllerStatus = Export<MaaControllerWaitCall>(module, nameof(MaaControllerStatus));
        MaaTaskerStatus = Export<MaaTaskerWaitCall>(module, nameof(MaaTaskerStatus));
        MaaTaskerPostStop = Export<MaaTaskerPostStopCall>(module, nameof(MaaTaskerPostStop));
        MaaTaskerStopping = Export<MaaTaskerRunningCall>(module, nameof(MaaTaskerStopping));
        MaaTaskerAddSink = Export<MaaTaskerAddSinkCall>(module, nameof(MaaTaskerAddSink));
        MaaTaskerRemoveSink = Export<MaaTaskerRemoveSinkCall>(module, nameof(MaaTaskerRemoveSink));
        MaaResourceCreate = Export<MaaResourceCreateCall>(module, nameof(MaaResourceCreate));
        MaaResourceDestroy = Export<MaaResourceDestroyCall>(module, nameof(MaaResourceDestroy));
        MaaResourcePostBundle = Export<MaaResourcePostBundleCall>(module, nameof(MaaResourcePostBundle));
        MaaCustomControllerCreate = Export<MaaCustomControllerCreateCall>(module, nameof(MaaCustomControllerCreate));
        MaaControllerDestroy = Export<MaaControllerDestroyCall>(module, nameof(MaaControllerDestroy));
        MaaControllerSetOption = Export<MaaControllerSetOptionCall>(module, nameof(MaaControllerSetOption));
        MaaControllerPostConnection = Export<MaaControllerPostConnectionCall>(module, nameof(MaaControllerPostConnection));
        MaaTaskerCreate = Export<MaaTaskerCreateCall>(module, nameof(MaaTaskerCreate));
        MaaTaskerDestroy = Export<MaaTaskerDestroyCall>(module, nameof(MaaTaskerDestroy));
        MaaTaskerBindResource = Export<MaaTaskerBindResourceCall>(module, nameof(MaaTaskerBindResource));
        MaaTaskerBindController = Export<MaaTaskerBindControllerCall>(module, nameof(MaaTaskerBindController));
        MaaTaskerInited = Export<MaaTaskerInitedCall>(module, nameof(MaaTaskerInited));
        MaaTaskerPostTask = Export<MaaTaskerPostTaskCall>(module, nameof(MaaTaskerPostTask));
        PostBytes = Export<PostBytesCall>(module, nameof(MaaTaskerPostTask));
        MaaTaskerRunning = Export<MaaTaskerRunningCall>(module, nameof(MaaTaskerRunning));
        MaaImageBufferSetEncoded = Export<MaaImageBufferSetEncodedCall>(module, nameof(MaaImageBufferSetEncoded));
        MaaStringBufferSet = Export<MaaStringBufferSetCall>(module, nameof(MaaStringBufferSet));
    }

    internal static MaaNative Load(string path)
    {
        path = Path.GetFullPath(path);
        // The vendor scans this directory during module initialization, before any session policy can run.
        if (Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, "plugins"))) throw new IOException("maa_undeclared_native_plugins");
        var controllerPath = Path.Combine(Path.GetDirectoryName(path)!, "MaaCustomControlUnit.dll");
        var search = DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32;
        var module = NativeLibrary.Load(path, typeof(MaaNative).Assembly, search);
        nint controllerModule = 0;
        try
        {
            // The framework loads this controller later through Win32's default search; bind its dependencies first.
            controllerModule = NativeLibrary.Load(controllerPath, typeof(MaaNative).Assembly, search);
            return new(module, controllerModule);
        }
        catch
        {
            try { if (controllerModule != 0) NativeLibrary.Free(controllerModule); }
            finally { NativeLibrary.Free(module); }
            throw;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate long MaaTaskerPostStopCall(nint tasker);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate long MaaTaskerAddSinkCall(nint tasker, nint sink, nint argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MaaTaskerRemoveSinkCall(nint tasker, long sinkId);
    internal MaaSetGlobalOptionCall MaaGlobalSetOption { get; }
    internal MaaResourceWaitCall MaaResourceStatus { get; }
    internal MaaTaskerRunningCall MaaResourceLoaded { get; }
    internal MaaControllerWaitCall MaaControllerStatus { get; }
    internal MaaTaskerWaitCall MaaTaskerStatus { get; }
    internal MaaTaskerPostStopCall MaaTaskerPostStop { get; }
    internal MaaTaskerRunningCall MaaTaskerStopping { get; }
    internal MaaTaskerAddSinkCall MaaTaskerAddSink { get; }
    internal MaaTaskerRemoveSinkCall MaaTaskerRemoveSink { get; }

    private static T Export<T>(nint module, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
    internal T Resolve<T>(string name) where T : Delegate => Export<T>(_module, name);

    public void Dispose()
    {
        var controller = Interlocked.Exchange(ref _imageControllerModule, 0);
        var module = Interlocked.Exchange(ref _module, 0);
        try { if (controller != 0) NativeLibrary.Free(controller); }
        finally { if (module != 0) NativeLibrary.Free(module); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MaaVersionCall();
    internal MaaVersionCall MaaVersion { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaSetGlobalOptionCall(int option, byte[] value, ulong size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MaaResourceCreateCall();
    internal MaaResourceCreateCall MaaResourceCreate { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MaaResourceDestroyCall(nint resource);
    internal MaaResourceDestroyCall MaaResourceDestroy { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate long MaaResourcePostBundleCall(nint resource, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    internal MaaResourcePostBundleCall MaaResourcePostBundle { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MaaResourceWaitCall(nint resource, long request);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MaaCustomControllerCreateCall(nint callbacks, nint argument);
    internal MaaCustomControllerCreateCall MaaCustomControllerCreate { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MaaControllerDestroyCall(nint controller);
    internal MaaControllerDestroyCall MaaControllerDestroy { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaControllerSetOptionCall(nint controller, int option, byte[] value, ulong size);
    internal MaaControllerSetOptionCall MaaControllerSetOption { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate long MaaControllerPostConnectionCall(nint controller);
    internal MaaControllerPostConnectionCall MaaControllerPostConnection { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MaaControllerWaitCall(nint controller, long request);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MaaTaskerCreateCall();
    internal MaaTaskerCreateCall MaaTaskerCreate { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MaaTaskerDestroyCall(nint tasker);
    internal MaaTaskerDestroyCall MaaTaskerDestroy { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaTaskerBindResourceCall(nint tasker, nint resource);
    internal MaaTaskerBindResourceCall MaaTaskerBindResource { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaTaskerBindControllerCall(nint tasker, nint controller);
    internal MaaTaskerBindControllerCall MaaTaskerBindController { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaTaskerInitedCall(nint tasker);
    internal MaaTaskerInitedCall MaaTaskerInited { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate long MaaTaskerPostTaskCall(nint tasker, [MarshalAs(UnmanagedType.LPUTF8Str)] string entry,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pipelineOverride);
    internal MaaTaskerPostTaskCall MaaTaskerPostTask { get; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate long PostBytesCall(nint tasker, [MarshalAs(UnmanagedType.LPUTF8Str)] string entry, nint pipeline);
    internal PostBytesCall PostBytes { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MaaTaskerWaitCall(nint tasker, long task);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaTaskerRunningCall(nint tasker);
    internal MaaTaskerRunningCall MaaTaskerRunning { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaImageBufferSetEncodedCall(nint image, byte[] data, ulong size);
    internal MaaImageBufferSetEncodedCall MaaImageBufferSetEncoded { get; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate byte MaaStringBufferSetCall(nint buffer, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    internal MaaStringBufferSetCall MaaStringBufferSet { get; }
}

internal sealed class MaaNativeQueries(MaaNative native)
{
    internal void CheckResource(nint resource, bool outputScope)
    {
        var create = native.Resolve<Create>("MaaStringListBufferCreate"); var destroy = native.Resolve<Destroy>("MaaStringListBufferDestroy");
        var list = create(); if (list == 0) throw new IOException("maa_node_list_create_failed");
        try
        {
            if (native.Resolve<ListNodes>("MaaResourceGetNodeList")(resource, list) == 0) throw new IOException("maa_node_list_failed");
            var count = native.Resolve<Size>("MaaStringListBufferSize")(list);
            if (count > 65536) throw new IOException("maa_node_count_budget");
            long total = 0;
            for (ulong index = 0; index < count; index++)
            {
                var name = Read(native.Resolve<At>("MaaStringListBufferAt")(list, index));
                var data = ReadNode(resource, name); total += Encoding.UTF8.GetByteCount(data);
                if (total > 64 * 1024 * 1024) throw new IOException("maa_node_data_budget");
                var node = MaaJson.Read(Encoding.UTF8.GetBytes(data));
                MaaPipelineGuard.Check(node, outputScope);
                if (node["action"]?["type"]?.GetValue<string>() == "Screencap") MaaScreencapPolicy.Name(name);
            }
            if (outputScope)
            {
                using var buffer = new Buffer(native);
                if (native.Resolve<GetNode>("MaaResourceGetDefaultActionParam")(resource, "Screencap", buffer.Handle) == 0)
                    throw new IOException("maa_screencap_defaults_failed");
                MaaScreencapPolicy.Parameters(MaaJson.Read(Encoding.UTF8.GetBytes(Read(buffer.Handle))));
            }
        }
        finally { destroy(list); }
    }
    private string ReadNode(nint resource, string name)
    {
        using var buffer = new Buffer(native);
        if (native.Resolve<GetNode>("MaaResourceGetNodeData")(resource, name, buffer.Handle) == 0) throw new IOException("maa_node_data_failed");
        return Read(buffer.Handle);
    }
    internal MaaNativeAction ReadAction(nint tasker, string node)
    {
        if (native.Resolve<Latest>("MaaTaskerGetLatestNode")(tasker, node, out var id) == 0) throw new IOException("maa_node_history_missing");
        using var name = new Buffer(native); using var action = new Buffer(native); using var detail = new Buffer(native);
        if (native.Resolve<NodeDetail>("MaaTaskerGetNodeDetail")(tasker, id, name.Handle, out _, out var actionId, out _) == 0)
            throw new IOException("maa_node_history_failed");
        if (native.Resolve<ActionDetail>("MaaTaskerGetActionDetail")(tasker, actionId, name.Handle, action.Handle, out _, out var success, detail.Handle) == 0)
            throw new IOException("maa_action_history_failed");
        return new(Read(name.Handle), Read(action.Handle), success != 0, Read(detail.Handle));
    }
    private string Read(nint buffer)
    {
        var size = native.Resolve<Size>("MaaStringBufferSize")(buffer);
        if (size > 262144) throw new IOException("maa_node_string_budget");
        var pointer = native.Resolve<Get>("MaaStringBufferGet")(buffer);
        if (pointer == 0 && size != 0) throw new IOException("maa_node_string_missing");
        var bytes = new byte[(int)size]; if (size != 0) Marshal.Copy(pointer, bytes, 0, bytes.Length);
        return new UTF8Encoding(false, true).GetString(bytes);
    }
    private sealed class Buffer : IDisposable
    {
        private readonly Destroy destroy;
        internal nint Handle { get; }
        internal Buffer(MaaNative native)
        {
            destroy = native.Resolve<Destroy>("MaaStringBufferDestroy"); Handle = native.Resolve<Create>("MaaStringBufferCreate")();
            if (Handle == 0) throw new IOException("maa_string_buffer_create_failed");
        }
        public void Dispose() => destroy(Handle);
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int X, Y, Width, Height; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Create();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Destroy(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong Size(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Get(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint At(nint handle, ulong index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ListNodes(nint resource, nint list);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte GetNode(nint resource, [MarshalAs(UnmanagedType.LPUTF8Str)] string node, nint buffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Latest(nint tasker, [MarshalAs(UnmanagedType.LPUTF8Str)] string node, out long id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte NodeDetail(nint tasker, long id, nint node, out long reco, out long action, out byte completed);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ActionDetail(nint tasker, long id, nint node, nint action, out Rect box, out byte success, nint detail);
}
