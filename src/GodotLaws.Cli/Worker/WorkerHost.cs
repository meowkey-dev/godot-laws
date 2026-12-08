using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using GodotLaws.Cli.Supervision;
using GodotLaws.Core;

namespace GodotLaws.Cli.Worker;

/// <summary>Runs trusted law code only in the supervised child process.</summary>
public static class WorkerHost
{
    public static async Task<int> RunAsync()
    {
        var pipeName = Environment.GetEnvironmentVariable("GODOT_LAWS_PROTOCOL_PIPE");
        if (string.IsNullOrWhiteSpace(pipeName)) return 2;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5_000);
        WorkerRequest? request = null;
        long sequence = 0;
        try
        {
            request = await ReadRequest(pipe);
            if (request.ProtocolVersion != WorkerProtocol.Version || string.IsNullOrWhiteSpace(request.RunId) || !Enum.IsDefined(request.Mode))
                throw new InvalidDataException("Unsupported request version or run ID.");
            request.Limits.Validate();
            if (request.Mode == WorkerMode.Inspect && request.Scope.Kind == VerificationScopeKind.Case)
                throw new InvalidDataException("Inspection does not accept case scope.");
            var lawPath = Path.GetFullPath(request.LawAssemblyPath);
            if (!File.Exists(lawPath)) throw new FileNotFoundException("Law assembly not found.", lawPath);
            var resolver = new AssemblyDependencyResolver(lawPath);
            Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
            {
                if (name.Name == typeof(LawExecutor).Assembly.GetName().Name) return typeof(LawExecutor).Assembly;
                var path = resolver.ResolveAssemblyToPath(name);
                return path is null ? null : context.LoadFromAssemblyPath(path);
            }
            AssemblyLoadContext.Default.Resolving += Resolve;
            try
            {
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(lawPath);
                var lawIdentity = Identity(lawPath);
                var dependencies = Directory.EnumerateFiles(Path.GetDirectoryName(lawPath)!, "*.dll")
                    .Where(path => !Path.GetFullPath(path).Equals(lawPath, StringComparison.OrdinalIgnoreCase))
                    .Where(path => !Path.GetFileName(path).Equals("GodotLaws.Core.dll", StringComparison.OrdinalIgnoreCase))
                    .Select(Identity).OrderBy(identity => identity.Name, StringComparer.Ordinal).ToImmutableArray();
                var replay = new ReplayContext(request.CoverageInputs.IsDefault ? [] : request.CoverageInputs,
                    lawIdentity, dependencies);
                var selector = request.Scope.Kind == VerificationScopeKind.Laws && request.Scope.SelectedIdentifiers.Length == 1
                    ? request.Scope.SelectedIdentifiers[0] : null;
                if (request.Scope.Kind == VerificationScopeKind.Laws && selector is null)
                    throw new InvalidDataException("The MVP accepts one --law selector per run.");
                var scopeCaseId = request.Scope.Kind == VerificationScopeKind.Case ? request.Scope.CaseId : null;
                void Progress(WorkerMessage message)
                {
                    if (message is WorkerFinished finished)
                        message = new WorkerFinished(finished.Report with
                        {
                            LawAssembly = lawIdentity,
                            GameDependencies = dependencies
                        });
                    Send(pipe, new WorkerEnvelope(WorkerProtocol.Version, request.RunId, sequence++, message))
                        .GetAwaiter().GetResult();
                }
                if (request.Mode == WorkerMode.Inspect)
                {
                    var inspection = CoverageInspector.Inspect(assembly.GetTypes(), request.Limits, selector, replayContext: replay);
                    await Send(pipe, new WorkerEnvelope(WorkerProtocol.Version, request.RunId, sequence++, new WorkerInspectionFinished(inspection)));
                    return 0;
                }
                _ = LawExecutor.Run(assembly.GetTypes(), request.Limits, selector, Progress,
                    replayContext: replay, caseId: scopeCaseId);
                return 0;
            }
            finally { AssemblyLoadContext.Default.Resolving -= Resolve; }
        }
        catch (Exception ex)
        {
            if (request is null) return 2;
            var diagnostic = new Diagnostic("WorkerError", ex.GetType().Name + ": " + ex.Message);
            try
            {
                await Send(pipe, new WorkerEnvelope(WorkerProtocol.Version, request.RunId, sequence++, new WorkerDiagnostic(diagnostic)));
                if (request.Mode == WorkerMode.Inspect)
                {
                    var inspection = new CoverageInspectionReport(1, "coverageInspection", InspectionStatus.Error,
                        request.Scope, null, [], null, request.Limits, [diagnostic]);
                    await Send(pipe, new WorkerEnvelope(WorkerProtocol.Version, request.RunId, sequence++, new WorkerInspectionFinished(inspection)));
                    return 0;
                }
                var report = new VerificationReport(WorkerProtocol.ReportSchemaVersion, WorkerProtocol.ToolVersion, request.Scope,
                    VerificationOutcome.Error, DateTimeOffset.UtcNow, TimeSpan.Zero, null, [], null, [],
                    new Coverage(0, null, false, false), [diagnostic]);
                await Send(pipe, new WorkerEnvelope(WorkerProtocol.Version, request.RunId, sequence++, new WorkerFinished(report)));
                return 0;
            }
            catch { return 2; }
        }
    }

    private static AssemblyIdentity Identity(string path) => new(
        AssemblyName.GetAssemblyName(path).Name ?? Path.GetFileNameWithoutExtension(path),
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());

    private static async Task<WorkerRequest> ReadRequest(Stream stream)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > WorkerSupervisor.MaxProtocolFrameBytes)
            throw new InvalidDataException("Invalid request frame length.");
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes);
        return JsonSerializer.Deserialize<WorkerRequest>(bytes, new JsonSerializerOptions { MaxDepth = 64 })
            ?? throw new InvalidDataException("Null request.");
    }

    private static async Task Send(Stream stream, WorkerEnvelope envelope)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope);
        if (bytes.Length > WorkerSupervisor.MaxProtocolFrameBytes)
            throw new InvalidDataException("Worker progress frame exceeds limit.");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header);
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }
}
