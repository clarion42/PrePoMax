using System;
using System.IO;
using System.Security.Cryptography;
using PrePoMax;

internal static class Rc2AdapterSmoke
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Reject(Action action, string name)
    {
        try { action(); }
        catch (ArgumentException) { Console.WriteLine("PASS reject " + name); return; }
        catch (InvalidDataException) { Console.WriteLine("PASS reject " + name); return; }
        catch (IOException) { Console.WriteLine("PASS reject " + name); return; }
        catch (System.Runtime.Serialization.SerializationException) { Console.WriteLine("PASS reject " + name); return; }
        throw new Exception("Incorrectly accepted " + name);
    }

    private static string JsonString(string value)
    {
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static void WriteResult(Rc2JobAdapter.PendingJob job, string inp, string hash, bool accepted = true)
    {
        File.WriteAllText(job.ResultPath,
            "{\"schema_version\":1,\"accepted\":" + (accepted ? "true" : "false") +
            ",\"status\":\"RC2_ACCEPTED\",\"engine_exit_code\":0,\"execution_profile\":\"INTEGRATION\"," +
            "\"extra_formats_status\":\"INP_ONLY\",\"cad_topology_mapping\":\"NOT_IMPLEMENTED\",\"inp\":" +
            JsonString(inp) + ",\"inp_sha256\":" + JsonString(hash) + "}");
    }

    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "RC2 test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string step = Path.Combine(root, "test.step");
            File.WriteAllText(step, "synthetic transport fixture, not CAD");
            var job = Rc2JobAdapter.Prepare(step, root);
            string request = File.ReadAllText(job.RequestPath);
            Require(request.Contains("\"mode\":1") && !request.Contains("\"sizes\"") &&
                    !request.Contains("cpu_limit") && !request.Contains("contact_mode"), "Unexpected defaults");
            Require(!Directory.Exists(job.OutputPath), "Output must not exist before engine execution");
            string runner = Path.Combine(root, "run_job.py");
            File.WriteAllText(runner, "# mock path");
            Require(Rc2JobAdapter.Arguments(runner, job).Contains(" --integration "), "Profile switch missing");
            var manual = Rc2JobAdapter.Prepare(step, root, 2, new double[][] { new double[] { 2, 5 } });
            Require(File.ReadAllText(manual.RequestPath).Contains("\"sizes\""), "Manual sizes missing");
            Require(manual.DirectoryPath != job.DirectoryPath, "Job directories collide");
            Reject(() => Rc2JobAdapter.Prepare(step, root, 4, new double[][] { new double[] { 2, 5 } }), "unmapped per-part manual sizes");
            Reject(() => Rc2JobAdapter.Prepare(step, root, 2, new double[][] { new double[] { 5, 2 } }), "reversed sizes");
            Reject(() => Rc2JobAdapter.Validate(job, false), "nonzero process status");
            Reject(() => Rc2JobAdapter.Validate(job, true), "missing result");
            string inp = Path.Combine(job.OutputPath, "MESH", "CALCULIX_HIBRIT_MONTAJ.inp");
            Directory.CreateDirectory(Path.GetDirectoryName(inp));
            File.WriteAllText(inp, "*NODE\n1,0,0,0\n");
            string hash;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(inp))
                hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            WriteResult(job, inp, hash);
            Require(Rc2JobAdapter.Validate(job, true) == inp, "Valid transport output rejected");
            Console.WriteLine("PASS valid INP transport and digest");
            WriteResult(job, inp, hash, false);
            Reject(() => Rc2JobAdapter.Validate(job, true), "rejected engine output");
            WriteResult(job, Path.Combine(root, "other.inp"), hash);
            Reject(() => Rc2JobAdapter.Validate(job, true), "foreign output");
            WriteResult(job, inp, "wrong");
            Reject(() => Rc2JobAdapter.Validate(job, true), "wrong digest");
            WriteResult(job, inp, hash);
            File.AppendAllText(inp, "tampered");
            Reject(() => Rc2JobAdapter.Validate(job, true), "changed INP");
            Console.WriteLine("PASS C# adapter transport only; no actual CAD mapping or FEA validated");
            return 0;
        }
        finally { Directory.Delete(root, true); }
    }
}
