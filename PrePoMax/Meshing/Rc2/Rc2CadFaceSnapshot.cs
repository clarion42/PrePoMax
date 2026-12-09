// Read-only native CAD face snapshot for an external mesher.
// No model mutation, UI changes, or mesh import.
using CaeGlobals;
using CaeMesh;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace PrePoMax
{
    internal static class Rc2CadFaceSnapshot
    {
        [DataContract]
        private sealed class Snapshot
        {
            [DataMember(Name = "schema_version")] public int Version = 1;
            [DataMember(Name = "parts")] public PartRecord[] Parts;
        }

        [DataContract]
        private sealed class PartRecord
        {
            [DataMember(Name = "source_id")] public string SourceId;
            [DataMember(Name = "part_id")] public int PartId;
            [DataMember(Name = "step")] public string Step;
            [DataMember(Name = "step_sha256")] public string StepHash;
            [DataMember(Name = "faces")] public FaceRecord[] Faces;
        }

        [DataContract]
        private sealed class FaceRecord
        {
            [DataMember(Name = "face_index")] public int Index;
            [DataMember(Name = "geometry_id")] public int GeometryId;
            [DataMember(Name = "kernel_id", EmitDefaultValue = false)] public int? KernelId;
            [DataMember(Name = "surface_type", EmitDefaultValue = false)] public string SurfaceType;
            [DataMember(Name = "points_mm")] public double[][] Points;
        }

        // Caller must suppress exploded views and independently export each
        // single CAD solid STEP in exactly the same global coordinate frame.
        // The caller must hold the geometry unchanged until export completes.
        internal static void Write(FeMesh geometry, IDictionary<string, string> partStepPaths, string output)
        {
            if (geometry == null || partStepPaths == null || partStepPaths.Count == 0)
                throw new ArgumentException("No CAD parts for RC2 snapshot.");
            var records = new List<PartRecord>();
            var geometryIds = new HashSet<int>();
            var partIds = new HashSet<int>();
            foreach (var entry in partStepPaths.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                BasePart basePart;
                if (!geometry.Parts.TryGetValue(entry.Key, out basePart))
                    throw new ArgumentException("Missing CAD part: " + entry.Key);
                var part = basePart as GeometryPart;
                if (part == null || part is CompoundGeometryPart || !part.IsCADPart ||
                    (part.PartType != PartType.Solid && part.PartType != PartType.SolidAsShell) || !partIds.Add(part.PartId))
                    throw new ArgumentException("Expected unique single CAD solid: " + entry.Key);
                // Native CAD solids are represented by surface triangles before volume meshing.
                // Require kernel solid metadata for SolidAsShell, not merely a closed triangulation.
                if (part.PartType == PartType.SolidAsShell &&
                    (part.GeometryMetadata == null || part.GeometryMetadata.GetEntities("solid").Length != 1))
                    throw new InvalidDataException("Expected exactly one native CAD solid: " + entry.Key);
                GeometryType faceGeometryType = part.PartType == PartType.SolidAsShell
                    ? GeometryType.ShellFrontSurface : GeometryType.SolidSurface;
                string step = Path.GetFullPath(entry.Value);
                if (!File.Exists(step) || !(String.Equals(Path.GetExtension(step), ".step", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(Path.GetExtension(step), ".stp", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Missing single-solid STEP: " + step);
                var vis = part.Visualization;
                if (vis == null || vis.FaceCount < 1)
                    throw new InvalidDataException("CAD part has no visualization faces.");
                var faceNodes = vis.GetSurfaceIdNodeIds();
                if (faceNodes.Count != vis.FaceCount)
                    throw new InvalidDataException("Incomplete CAD visualization.");
                var faces = new List<FaceRecord>();
                for (int i = 0; i < vis.FaceCount; i++)
                {
                    int geometryId = FeMesh.GetGeometryId(i, (int)faceGeometryType, part.PartId);
                    if (!geometryIds.Add(geometryId) || !faceNodes.ContainsKey(i) || faceNodes[i].Count < 3)
                        throw new InvalidDataException("Missing or duplicate CAD face identity.");
                    double[][] points = faceNodes[i].OrderBy(n => n).Select(n =>
                    {
                        double[] xyz = geometry.Nodes[n].Coor;
                        if (xyz == null || xyz.Length != 3 || xyz.Any(x => Double.IsNaN(x) || Double.IsInfinity(x)))
                            throw new InvalidDataException("Invalid CAD visualization coordinate.");
                        return xyz.ToArray();
                    }).ToArray();
                    faces.Add(new FaceRecord { Index = i, GeometryId = geometryId, Points = points,
                        SurfaceType = vis.FaceTypes != null && vis.FaceTypes.Length == vis.FaceCount
                            ? vis.FaceTypes[i].ToString() : null,
                        KernelId = vis.FaceKernelIds != null && vis.FaceKernelIds.Length == vis.FaceCount
                            ? (int?)vis.FaceKernelIds[i] : null });
                }
                string digest;
                using (var hash = SHA256.Create())
                using (var stream = File.OpenRead(step))
                    digest = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                records.Add(new PartRecord { SourceId = part.Name, PartId = part.PartId,
                    Step = step, StepHash = digest, Faces = faces.ToArray() });
            }
            using (var stream = new FileStream(output, FileMode.CreateNew))
                new DataContractJsonSerializer(typeof(Snapshot)).WriteObject(stream,
                    new Snapshot { Parts = records.ToArray() });
        }
    }
}
