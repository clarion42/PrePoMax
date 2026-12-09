// PrePoMax RC2 integration boundary. No geometry/model mutation here.
using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace PrePoMax
{
    internal sealed class Rc2JobAdapter
    {
        [DataContract]
        private sealed class Job
        {
            [DataMember(Name = "schema_version")] public int Version = 1;
            [DataMember(Name = "step")] public string Step;
            [DataMember(Name = "output")] public string Output;
            [DataMember(Name = "mode")] public int Mode;
            [DataMember(Name = "sizes", EmitDefaultValue = false)] public double[][] Sizes;
        }

        [DataContract]
        private sealed class Result
        {
            [DataMember(Name = "schema_version", IsRequired = true)] public int Version;
            [DataMember(Name = "accepted", IsRequired = true)] public bool Accepted;
            [DataMember(Name = "status", IsRequired = true)] public string Status;
            [DataMember(Name = "engine_exit_code", IsRequired = true)] public int ExitCode;
            [DataMember(Name = "execution_profile", IsRequired = true)] public string Profile;
            [DataMember(Name = "inp", IsRequired = true)] public string Inp;
            [DataMember(Name = "inp_sha256", IsRequired = true)] public string Hash;
            [DataMember(Name = "extra_formats_status", IsRequired = true)] public string Formats;
            [DataMember(Name = "cad_topology_mapping", IsRequired = true)] public string Mapping;
        }

        internal sealed class PendingJob
        {
            internal string DirectoryPath, RequestPath, ResultPath, OutputPath;
        }

        // The caller supplies the already exported whole STEP assembly.
        // Order-dependent per-part manual sizes are intentionally blocked until
        // the PrePoMax-to-STEP solid identity mapping has been proven.
        internal static PendingJob Prepare(string step, string workDirectory, int mode = 1, double[][] sizes = null)
        {
            step = Path.GetFullPath(step);
            if (!File.Exists(step) ||
                !(String.Equals(Path.GetExtension(step), ".step", StringComparison.OrdinalIgnoreCase) ||
                  String.Equals(Path.GetExtension(step), ".stp", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("STEP input missing or unsupported.");
            if (mode != 1 && mode != 2 && mode != 3)
                throw new ArgumentException("Per-part manual sizing requires a verified solid mapping.");
            if (mode == 2)
            {
                if (sizes == null || sizes.Length != 1 || sizes[0] == null || sizes[0].Length != 2 ||
                    !Positive(sizes[0][0]) || !Positive(sizes[0][1]) || sizes[0][0] > sizes[0][1])
                    throw new ArgumentException("Invalid global MIN/MAX.");
            }
            else if (sizes != null) throw new ArgumentException("Automatic modes do not accept manual sizes.");
            if (!Directory.Exists(workDirectory)) throw new DirectoryNotFoundException(workDirectory);
            string directory = Path.Combine(Path.GetFullPath(workDirectory), "rc2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var pending = new PendingJob {
                DirectoryPath = directory, RequestPath = Path.Combine(directory, "job.json"),
                ResultPath = Path.Combine(directory, "result.json"), OutputPath = Path.Combine(directory, "output")
            };
            // Defaults for CPU and contact are owned by the integration engine.
            using (var stream = new FileStream(pending.RequestPath, FileMode.CreateNew))
                new DataContractJsonSerializer(typeof(Job)).WriteObject(stream,
                    new Job { Step = step, Output = pending.OutputPath, Mode = mode, Sizes = sizes });
            return pending;
        }

        internal static string Arguments(string adapterPath, PendingJob job)
        {
            adapterPath = Path.GetFullPath(adapterPath);
            if (!File.Exists(adapterPath)) throw new FileNotFoundException("RC2 job adapter missing.", adapterPath);
            return "-X utf8 -u " + Quote(adapterPath) + " --integration " +
                Quote(job.RequestPath) + " " + Quote(job.ResultPath);
        }

        // Success means an authenticated-by-digest RC2 output, NOT a CAD binding.
        // Do not import into an existing CAD model until topology mapping passes.
        internal static string Validate(PendingJob job, bool processSucceeded)
        {
            if (!processSucceeded) throw new InvalidDataException("RC2 process failed.");
            Result result;
            using (var stream = File.OpenRead(job.ResultPath))
                result = (Result)new DataContractJsonSerializer(typeof(Result)).ReadObject(stream);
            if (result == null || result.Version != 1 || !result.Accepted ||
                result.Status != "RC2_ACCEPTED" || result.ExitCode != 0 ||
                result.Profile != "INTEGRATION" || result.Formats != "INP_ONLY" ||
                result.Mapping != "NOT_IMPLEMENTED")
                throw new InvalidDataException("Unexpected or rejected RC2 result.");
            string expected = Path.Combine(job.OutputPath, "MESH", "CALCULIX_HIBRIT_MONTAJ.inp");
            if (String.IsNullOrWhiteSpace(result.Inp) || !Path.IsPathRooted(result.Inp) ||
                !String.Equals(Path.GetFullPath(result.Inp), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("RC2 result references a different output.");
            if (!File.Exists(expected) || new FileInfo(expected).Length == 0)
                throw new InvalidDataException("RC2 INP missing or empty.");
            string hash;
            using (var algorithm = SHA256.Create())
            using (var stream = File.OpenRead(expected))
                hash = BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "");
            if (!String.Equals(hash, result.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("RC2 INP SHA256 mismatch.");
            return expected;
        }

        private static bool Positive(double v)
        {
            return v > 0 && !Double.IsInfinity(v) && !Double.IsNaN(v);
        }
        private static string Quote(string path)
        {
            if (path.IndexOf('"') >= 0 || path.EndsWith("\\", StringComparison.Ordinal))
                throw new ArgumentException("Invalid file argument.");
            return "\"" + path + "\"";
        }
    }
}
