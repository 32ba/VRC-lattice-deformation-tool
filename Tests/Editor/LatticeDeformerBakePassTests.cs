#if UNITY_EDITOR
using nadena.dev.ndmf;
using Net._32Ba.LatticeDeformationTool.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Net._32Ba.LatticeDeformationTool.Tests.Editor
{
    public sealed class LatticeDeformerBakePassTests
    {
        [Test]
        public void ShouldProcessDeformer_WhenComponentCheckboxIsOff_ReturnsFalse()
        {
            var go = new GameObject("DisabledComponentDeformer");
            try
            {
                var deformer = go.AddComponent<LatticeDeformer>();
                deformer.enabled = false;

                Assert.That(LatticeDeformerBakePass.ShouldProcessDeformer(deformer), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ShouldProcessDeformer_WhenInspectorEnabledCheckboxIsUnchecked_ReturnsFalse()
        {
            var go = new GameObject("InspectorDisabledComponentDeformer");
            try
            {
                var deformer = go.AddComponent<LatticeDeformer>();
                var serializedDeformer = new SerializedObject(deformer);
                serializedDeformer.FindProperty("m_Enabled").boolValue = false;
                serializedDeformer.ApplyModifiedPropertiesWithoutUndo();

                Assert.That(deformer.enabled, Is.False);
                Assert.That(LatticeDeformerBakePass.ShouldProcessDeformer(deformer), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ShouldProcessDeformer_WhenGameObjectIsInactive_ReturnsTrue()
        {
            var go = new GameObject("InactiveObjectDeformer");
            try
            {
                var deformer = go.AddComponent<LatticeDeformer>();
                go.SetActive(false);

                Assert.That(LatticeDeformerBakePass.ShouldProcessDeformer(deformer), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ShouldProcessDeformer_WhenActiveAndEnabled_ReturnsTrue()
        {
            var go = new GameObject("ActiveDeformer");
            try
            {
                var deformer = go.AddComponent<LatticeDeformer>();

                Assert.That(LatticeDeformerBakePass.ShouldProcessDeformer(deformer), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ValidateAllBeforeBake_WhenLaterDeformerIsInvalid_RejectsEntireSet()
        {
            var validObject = new GameObject("Valid First Deformer");
            var invalidObject = new GameObject("Invalid Second Deformer");
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one };
                mesh.triangles = new[] { 0, 1, 2, 1, 3, 2 };
                mesh.RecalculateBounds();

                var filter = validObject.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                validObject.AddComponent<MeshRenderer>();
                var valid = validObject.AddComponent<LatticeDeformer>();
                valid.Reset();

                invalidObject.AddComponent<MeshFilter>();
                invalidObject.AddComponent<MeshRenderer>();
                var invalid = invalidObject.AddComponent<LatticeDeformer>();

                LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("\\[MDV002\\]"));
                bool result = LatticeDeformerBakePass.ValidateAllBeforeBake(
                    new[] { valid, invalid },
                    out var firstInvalid);

                Assert.That(result, Is.False);
                Assert.That(firstInvalid, Is.SameAs(invalid));
                Assert.That(filter.sharedMesh, Is.SameAs(mesh),
                    "Preflight must not replace an earlier renderer mesh.");
                Assert.That(valid.RuntimeMesh, Is.Null,
                    "Preflight must not instantiate an earlier runtime mesh.");
            }
            finally
            {
                Object.DestroyImmediate(validObject);
                Object.DestroyImmediate(invalidObject);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void AdoptRegisteredReplacementSource_WhenRegisteredCopyHasSameTopology_RebindsAndPassesValidation()
        {
            var root = new GameObject("Avatar Root");
            var source = CreateQuadMesh("Source");
            Mesh replacement = null;
            try
            {
                var deformer = CreateMeshFilterDeformer(root, source, out var filter);
                replacement = Object.Instantiate(source);
                replacement.colors32 = null;

                using (new ObjectRegistryScope(new ObjectRegistry(root.transform)))
                {
                    ObjectRegistry.RegisterReplacedObject(source, replacement);
                    filter.sharedMesh = replacement;

                    LogAssert.Expect(LogType.Log, new System.Text.RegularExpressions.Regex("using '.*' as the source mesh"));
                    Assert.That(LatticeDeformerBakePass.AdoptRegisteredReplacementSource(deformer), Is.True);
                    Assert.That(deformer.SerializedSourceMesh, Is.SameAs(replacement));
                    Assert.That(deformer.SourceMesh, Is.SameAs(replacement));
                    Assert.That(
                        LatticeDeformerBakePass.ValidateAllBeforeBake(new[] { deformer }, out var firstInvalid),
                        Is.True);
                    Assert.That(firstInvalid, Is.Null);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(source);
                if (replacement != null) Object.DestroyImmediate(replacement);
            }
        }

        [Test]
        public void AdoptRegisteredReplacementSource_WhenCopyIsNotRegistered_LeavesSourceAndValidationRejects()
        {
            var root = new GameObject("Avatar Root");
            var source = CreateQuadMesh("Source");
            Mesh replacement = null;
            try
            {
                var deformer = CreateMeshFilterDeformer(root, source, out var filter);
                replacement = Object.Instantiate(source);

                using (new ObjectRegistryScope(new ObjectRegistry(root.transform)))
                {
                    filter.sharedMesh = replacement;

                    Assert.That(LatticeDeformerBakePass.AdoptRegisteredReplacementSource(deformer), Is.False);
                    Assert.That(deformer.SerializedSourceMesh, Is.SameAs(source));

                    LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("\\[MDV003\\]"));
                    Assert.That(
                        LatticeDeformerBakePass.ValidateAllBeforeBake(new[] { deformer }, out var firstInvalid),
                        Is.False);
                    Assert.That(firstInvalid, Is.SameAs(deformer));
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(source);
                if (replacement != null) Object.DestroyImmediate(replacement);
            }
        }

        [Test]
        public void AdoptRegisteredReplacementSource_WhenRegisteredCopyChangesTopology_KeepsSerializedSource()
        {
            var root = new GameObject("Avatar Root");
            var source = CreateQuadMesh("Source");
            Mesh replacement = null;
            try
            {
                var deformer = CreateMeshFilterDeformer(root, source, out var filter);
                replacement = Object.Instantiate(source);
                replacement.triangles = new[] { 0, 2, 1, 1, 2, 3 };

                using (new ObjectRegistryScope(new ObjectRegistry(root.transform)))
                {
                    ObjectRegistry.RegisterReplacedObject(source, replacement);
                    filter.sharedMesh = replacement;

                    LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("vertex count or topology differs"));
                    Assert.That(LatticeDeformerBakePass.AdoptRegisteredReplacementSource(deformer), Is.False);
                    Assert.That(deformer.SerializedSourceMesh, Is.SameAs(source));
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(source);
                if (replacement != null) Object.DestroyImmediate(replacement);
            }
        }

        private static Mesh CreateQuadMesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one };
            mesh.triangles = new[] { 0, 1, 2, 1, 3, 2 };
            mesh.colors32 = new[]
            {
                new Color32(255, 0, 0, 255), new Color32(0, 255, 0, 255),
                new Color32(0, 0, 255, 255), new Color32(255, 255, 0, 255)
            };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static LatticeDeformer CreateMeshFilterDeformer(GameObject root, Mesh source, out MeshFilter filter)
        {
            var go = new GameObject("Deformed Mesh");
            go.transform.SetParent(root.transform, false);
            filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = source;
            go.AddComponent<MeshRenderer>();
            var deformer = go.AddComponent<LatticeDeformer>();
            deformer.Reset();
            Assert.That(deformer.SerializedSourceMesh, Is.SameAs(source));
            return deformer;
        }

        [Test]
        public void ValidateAllBeforeBake_IgnoresDisabledInvalidDeformer()
        {
            var invalidObject = new GameObject("Disabled Invalid Deformer");
            try
            {
                var invalid = invalidObject.AddComponent<LatticeDeformer>();
                invalid.enabled = false;

                Assert.That(
                    LatticeDeformerBakePass.ValidateAllBeforeBake(
                        new[] { invalid },
                        out var firstInvalid),
                    Is.True);
                Assert.That(firstInvalid, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(invalidObject);
            }
        }
    }
}
#endif
