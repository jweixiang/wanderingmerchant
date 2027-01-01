using System.Runtime.InteropServices;
using System.Text;

// Only GPU verification constructs this object. CPU checks need no OpenCL runtime.
internal sealed class OpenClKernel : IDisposable
{
    private readonly int _inputWords, _outputWords;
    private readonly Lock _gate = new();
    private nint _context, _queue, _program, _kernel, _input, _output;
    internal string DeviceName { get; }

    internal OpenClKernel(string source, string entry, int inputWords, int outputWords)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputWords);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputWords);
        _inputWords = inputWords;
        _outputWords = outputWords;
        try
        {
            var (device, name) = SelectGpu();
            DeviceName = name;
            _context = clCreateContext(0, 1, in device, 0, 0, out int error);
            Check(error, nameof(clCreateContext));
            _queue = clCreateCommandQueue(_context, device, 0, out error);
            Check(error, nameof(clCreateCommandQueue));

            nint text = Marshal.StringToCoTaskMemUTF8(source);
            try { _program = clCreateProgramWithSource(_context, 1, in text, 0, out error); }
            finally { Marshal.FreeCoTaskMem(text); }
            Check(error, nameof(clCreateProgramWithSource));
            error = clBuildProgram(_program, 1, in device, "-cl-std=CL1.2", 0, 0);
            if (error != 0)
            {
                const uint buildLog = 0x1183;
                Check(clGetProgramBuildInfo(_program, device, buildLog, 0, null, out nuint size), nameof(clGetProgramBuildInfo));
                var log = new byte[size];
                Check(clGetProgramBuildInfo(_program, device, buildLog, size, log, out _), nameof(clGetProgramBuildInfo));
                throw new InvalidOperationException($"OpenCL build failed ({error}) on {name}:\n{Decode(log)}");
            }
            _kernel = clCreateKernel(_program, entry, out error);
            Check(error, nameof(clCreateKernel));
            const ulong readOnly = 4, writeOnly = 2;
            _input = clCreateBuffer(_context, readOnly, Bytes(inputWords), 0, out error);
            Check(error, nameof(clCreateBuffer));
            _output = clCreateBuffer(_context, writeOnly, Bytes(outputWords), 0, out error);
            Check(error, nameof(clCreateBuffer));
            Check(clSetKernelArg(_kernel, 0, (nuint)IntPtr.Size, in _input), nameof(clSetKernelArg));
            Check(clSetKernelArg(_kernel, 1, (nuint)IntPtr.Size, in _output), nameof(clSetKernelArg));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Run(ReadOnlySpan<uint> input, Span<uint> output, int workItems)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workItems);
        if (input.IsEmpty || input.Length > _inputWords) throw new ArgumentOutOfRangeException(nameof(input));
        if (output.IsEmpty || output.Length > _outputWords) throw new ArgumentOutOfRangeException(nameof(output));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workItems, output.Length);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_kernel == 0, this);
            // Blocking transfers keep the managed byrefs pinned until the driver is done.
            // The in-order queue makes the final read wait for kernel completion.
            nuint count = (nuint)workItems;
            Check(clEnqueueWriteBuffer(_queue, _input, 1, 0, Bytes(input.Length),
                in MemoryMarshal.GetReference(input), 0, 0, 0), nameof(clEnqueueWriteBuffer));
            Check(clEnqueueNDRangeKernel(_queue, _kernel, 1, 0, in count, 0, 0, 0, 0), nameof(clEnqueueNDRangeKernel));
            Check(clEnqueueReadBuffer(_queue, _output, 1, 0, Bytes(output.Length),
                ref MemoryMarshal.GetReference(output), 0, 0, 0), nameof(clEnqueueReadBuffer));
        }
    }

    private static (nint Device, string Name) SelectGpu()
    {
        const ulong gpu = 4;
        const int noDevices = -1, noPlatforms = -1001;
        const uint type = 0x1000, units = 0x1002, available = 0x1027, compiler = 0x1028, name = 0x102B, version = 0x102F;
        int status = clGetPlatformIDs(0, null, out uint count);
        if (status == noPlatforms || (status == 0 && count == 0))
            throw new InvalidOperationException("No OpenCL platforms found.");
        Check(status, nameof(clGetPlatformIDs));
        var platforms = new nint[count];
        Check(clGetPlatformIDs(count, platforms, out _), nameof(clGetPlatformIDs));
        var candidates = new List<(nint Device, string Name, bool Native, uint Units)>();
        foreach (nint platform in platforms)
        {
            status = clGetDeviceIDs(platform, gpu, 0, null, out uint n);
            if (status == noDevices) continue;
            Check(status, nameof(clGetDeviceIDs));
            var devices = new nint[n];
            Check(clGetDeviceIDs(platform, gpu, n, devices, out _), nameof(clGetDeviceIDs));
            foreach (nint device in devices)
            {
                byte[] Info(uint key)
                {
                    Check(clGetDeviceInfo(device, key, 0, null, out nuint size), nameof(clGetDeviceInfo));
                    var data = new byte[size];
                    Check(clGetDeviceInfo(device, key, size, data, out _), nameof(clGetDeviceInfo));
                    return data;
                }
                if ((BitConverter.ToUInt64(Info(type)) & gpu) == 0 ||
                    BitConverter.ToUInt32(Info(available)) == 0 || BitConverter.ToUInt32(Info(compiler)) == 0) continue;
                string deviceName = Decode(Info(name)).Trim();
                if (deviceName.Length == 0) continue;
                string api = Decode(Info(version));
                if (api.StartsWith("OpenCL 1.0") || api.StartsWith("OpenCL 1.1")) continue;
                candidates.Add((device, deviceName, !api.Contains("D3D12"), BitConverter.ToUInt32(Info(units))));
            }
        }
        if (candidates.Count == 0) throw new InvalidOperationException("No available OpenCL 1.2 GPU with a compiler.");
        var best = candidates.OrderByDescending(d => d.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.Native).ThenByDescending(d => d.Units).First();
        return (best.Device, best.Name);
    }

    private static string Decode(byte[] data) => Encoding.UTF8.GetString(data).TrimEnd('\0');
    private static nuint Bytes(int words) => checked((nuint)words * sizeof(uint));

    private static void Check(int status, string call)
    {
        if (status != 0) throw new InvalidOperationException($"OpenCL {call} failed ({status}).");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_output != 0) clReleaseMemObject(_output);
            if (_input != 0) clReleaseMemObject(_input);
            if (_kernel != 0) clReleaseKernel(_kernel);
            if (_program != 0) clReleaseProgram(_program);
            if (_queue != 0) clReleaseCommandQueue(_queue);
            if (_context != 0) clReleaseContext(_context);
            _output = _input = _kernel = _program = _queue = _context = 0;
        }
        GC.SuppressFinalize(this);
    }

    ~OpenClKernel() => Dispose();

    private const string Cl = "OpenCL";
    [DllImport(Cl)] private static extern int clGetPlatformIDs(uint n, [Out] nint[]? platforms, out uint count);
    [DllImport(Cl)] private static extern int clGetDeviceIDs(nint platform, ulong type, uint n, [Out] nint[]? devices, out uint count);
    [DllImport(Cl)] private static extern int clGetDeviceInfo(nint device, uint key, nuint size, [Out] byte[]? data, out nuint used);
    [DllImport(Cl)] private static extern nint clCreateContext(nint props, uint n, in nint device, nint callback, nint user, out int error);
    [DllImport(Cl)] private static extern nint clCreateCommandQueue(nint context, nint device, ulong props, out int error);
    [DllImport(Cl)] private static extern nint clCreateProgramWithSource(nint context, uint n, in nint source, nint lengths, out int error);
    [DllImport(Cl)] private static extern int clBuildProgram(nint program, uint n, in nint device, string options, nint callback, nint user);
    [DllImport(Cl)] private static extern int clGetProgramBuildInfo(nint program, nint device, uint key, nuint size, [Out] byte[]? data, out nuint used);
    [DllImport(Cl)] private static extern nint clCreateKernel(nint program, string entry, out int error);
    [DllImport(Cl)] private static extern nint clCreateBuffer(nint context, ulong flags, nuint size, nint ptr, out int error);
    [DllImport(Cl)] private static extern int clSetKernelArg(nint kernel, uint index, nuint size, in nint buffer);
    [DllImport(Cl)] private static extern int clEnqueueWriteBuffer(nint queue, nint buffer, uint blocking, nuint offset, nuint size, in uint src, uint n, nint wait, nint evt);
    [DllImport(Cl)] private static extern int clEnqueueNDRangeKernel(nint queue, nint kernel, uint dim, nint offset, in nuint count, nint local, uint n, nint wait, nint evt);
    [DllImport(Cl)] private static extern int clEnqueueReadBuffer(nint queue, nint buffer, uint blocking, nuint offset, nuint size, ref uint dst, uint n, nint wait, nint evt);
    [DllImport(Cl)] private static extern int clReleaseMemObject(nint buffer);
    [DllImport(Cl)] private static extern int clReleaseKernel(nint kernel);
    [DllImport(Cl)] private static extern int clReleaseProgram(nint program);
    [DllImport(Cl)] private static extern int clReleaseCommandQueue(nint queue);
    [DllImport(Cl)] private static extern int clReleaseContext(nint context);
}
