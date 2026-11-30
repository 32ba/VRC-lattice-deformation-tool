using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using nadena.dev.ndmf;
using Net._32Ba.LatticeDeformationTool;
using Net._32Ba.LatticeDeformationTool.Editor.WeightTransfer;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: nadena.dev.ndmf.ExportsPlugin(typeof(Net._32Ba.LatticeDeformationTool.Editor.LatticeDeformerNDMFPlugin))]

namespace Net._32Ba.LatticeDeformationTool.Editor
{
    [ExcludeFromCodeCoverage]
    internal sealed class LatticeDeformerNDMFPlugin : Plugin<LatticeDeformerNDMFPlugin>
    {
        public override string QualifiedName => "net.32ba.lattice-deformation-tool";
        public override string DisplayName => LatticeLocalization.Tr(LocKey.MeshDeformer);

        protected override void Configure()
        {
            InPhase(BuildPhase.Transforming)
                .Run(LatticeDeformerBakePass.Instance)
                .PreviewingWith(new LatticeDeformerPreviewFilter(
                    LatticeDeformerPreviewFilter.Placement.BeforeTopologyChanges))
                .BeforePlugin("com.anatawa12.avatar-optimizer");

            // Position-dependent optimizers must see the same deformed surface
            // as Bake. Published revisions rebuild downstream preview consumers;
            // the session still updates its owned mesh during interactive edits.

        }
    }

    internal sealed class LatticeDeformerBakePass : Pass<LatticeDeformerBakePass>
    {
        [ExcludeFromCodeCoverage]
        protected override void Execute(BuildContext context)
        {
            var deformers = context.AvatarRootObject.GetComponentsInChildren<LatticeDeformer>(true);
            if (deformers == null || deformers.Length == 0)
            {
                return;
            }

            // Earlier NDMF passes may swap the renderer mesh for a registered copy
            // (e.g. VRCQuestTools strips vertex colors for Android). Adopt such copies
            // as the source so validation passes and their changes survive the bake.
            foreach (var deformer in deformers)
            {
                AdoptRegisteredReplacementSource(deformer);
            }

            // Validate the complete build set before any mesh is instantiated, saved, or
            // assigned. Processing one component at a time would otherwise leave earlier
            // renderers mutated when a later component fails validation.
            if (!ValidateAllBeforeBake(deformers, out var firstInvalid))
            {
                string invalidName = firstInvalid != null ? firstInvalid.name : "unknown";
                throw new InvalidOperationException(
                    $"Mesh Deformer validation failed for '{invalidName}'. See MDV diagnostic codes in the Editor log.");
            }

            foreach (var deformer in deformers)
            {
                ProcessValidatedDeformer(context, deformer);
            }
        }

        [ExcludeFromCodeCoverage]
        private static void ProcessValidatedDeformer(BuildContext context, LatticeDeformer deformer)
        {
            if (!ShouldProcessDeformer(deformer))
            {
                return;
            }

            var skinnedMesh = deformer.GetComponent<SkinnedMeshRenderer>();
            var meshFilter = deformer.GetComponent<MeshFilter>();

            var bakedMesh = deformer.Deform(false) ?? deformer.RuntimeMesh;
            if (bakedMesh == null)
            {
                throw new InvalidOperationException(
                    $"Validated Mesh Deformer '{deformer.name}' did not produce an output mesh.");
            }

            var sourceMesh = deformer.SourceMesh;
            if (sourceMesh == null)
            {
                if (skinnedMesh != null)
                {
                    sourceMesh = skinnedMesh.sharedMesh;
                }
                else if (meshFilter != null)
                {
                    sourceMesh = meshFilter.sharedMesh;
                }
            }

            if (sourceMesh == null)
            {
                throw new InvalidOperationException(
                    $"Validated Mesh Deformer '{deformer.name}' lost its source mesh before export.");
            }

            var ownerName = skinnedMesh != null ? skinnedMesh.name : meshFilter != null ? meshFilter.name : deformer.name;

            var exportMesh = Object.Instantiate(bakedMesh);
            if (!string.IsNullOrEmpty(ownerName))
            {
                exportMesh.name = ownerName + "_MeshDeformed";
            }

            // Recalculate bone weights if enabled and using SkinnedMeshRenderer
            if (deformer.RecalculateBoneWeights && skinnedMesh != null && sourceMesh.boneWeights != null && sourceMesh.boneWeights.Length > 0)
            {
                var settingsData = deformer.WeightTransferSettings;
                var settings = new WeightTransferSettings
                {
                    maxTransferDistance = settingsData.maxTransferDistance,
                    normalAngleThreshold = settingsData.normalAngleThreshold,
                    enableInpainting = settingsData.enableInpainting,
                    maxIterations = settingsData.maxIterations,
                    tolerance = settingsData.tolerance
                };

                var result = RobustWeightTransfer.Transfer(sourceMesh, sourceMesh.boneWeights, exportMesh, settings);
                if (result.success)
                {
                    exportMesh.boneWeights = result.weights;
                    Debug.Log($"[MeshDeformer] Weight transfer completed for {ownerName}: {result.transferredCount} transferred, {result.inpaintedCount} inpainted out of {result.totalVertices} vertices.");
                }
                else
                {
                    Debug.LogWarning($"[MeshDeformer] Weight transfer failed for {ownerName}: {result.errorMessage}");
                }
            }

            exportMesh.UploadMeshData(false);

            context.AssetSaver.SaveAsset(exportMesh);
            ObjectRegistry.RegisterReplacedObject(sourceMesh, exportMesh);

            if (skinnedMesh != null)
            {
                skinnedMesh.sharedMesh = exportMesh;
            }
            else if (meshFilter != null)
            {
                meshFilter.sharedMesh = exportMesh;
            }

            using (deformer.SuppressMeshRestoration())
                Object.DestroyImmediate(deformer, true);
        }

        /// <summary>
        /// Rebinds the deformer to the renderer's current mesh when that mesh is registered
        /// in the NDMF ObjectRegistry as a replacement of the serialized source and keeps
        /// the same vertex count and topology. Anything else is left for the validator
        /// to reject.
        /// </summary>
        internal static bool AdoptRegisteredReplacementSource(LatticeDeformer deformer)
        {
            if (!ShouldProcessDeformer(deformer)) return false;

            var serialized = deformer.SerializedSourceMesh;
            var current = GetCurrentTargetMesh(deformer);
            if (serialized == null || current == null || current == serialized) return false;

            var reference = ObjectRegistry.GetReference(current);
            if (reference == null || reference.Object != serialized) return false;

            if (!deformer.TryRebindToEquivalentSource(current))
            {
                Debug.LogWarning(
                    $"[MeshDeformer] '{deformer.name}': the mesh '{current.name}' replaced the source mesh during the build, " +
                    "but its vertex count or topology differs, so it cannot be used as the source.", deformer);
                return false;
            }

            Debug.Log(
                $"[MeshDeformer] '{deformer.name}': using '{current.name}' as the source mesh (an earlier build step replaced '{serialized.name}').",
                deformer);
            return true;
        }

        internal static bool ShouldProcessDeformer(LatticeDeformer deformer)
        {
            return deformer != null && deformer.enabled;
        }

        internal static bool ValidateBeforeBake(LatticeDeformer deformer)
        {
            return !MeshDeformerValidator.HasErrors(ValidateBeforeBakeDiagnostics(deformer));
        }

        internal static bool ValidateAllBeforeBake(
            IReadOnlyList<LatticeDeformer> deformers,
            out LatticeDeformer firstInvalid)
        {
            firstInvalid = null;
            if (deformers == null) return true;

            for (int i = 0; i < deformers.Count; i++)
            {
                var deformer = deformers[i];
                if (!ShouldProcessDeformer(deformer)) continue;

                var diagnostics = ValidateBeforeBakeDiagnostics(deformer);
                MeshDeformerValidator.Log(diagnostics);
                if (firstInvalid == null && MeshDeformerValidator.HasErrors(diagnostics))
                {
                    firstInvalid = deformer;
                }
            }

            return firstInvalid == null;
        }

        internal static IReadOnlyList<MeshDeformerDiagnostic> ValidateBeforeBakeDiagnostics(LatticeDeformer deformer)
        {
            return MeshDeformerValidator.Validate(deformer, GetCurrentTargetMesh(deformer));
        }

        private static Mesh GetCurrentTargetMesh(LatticeDeformer deformer)
        {
            if (deformer == null) return null;
            var skinned = deformer.GetComponent<SkinnedMeshRenderer>();
            if (skinned != null) return skinned.sharedMesh;
            return deformer.GetComponent<MeshFilter>()?.sharedMesh;
        }
    }
}
