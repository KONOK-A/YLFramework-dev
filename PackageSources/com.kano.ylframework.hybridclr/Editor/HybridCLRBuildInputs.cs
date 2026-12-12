using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.ResourceManagement.Util;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    internal sealed class HybridCLRBuildInputs
    {
        private readonly AssetInput _profile;
        private readonly string _settings;
        private AssetInput[] _authoring;

        private HybridCLRBuildInputs(HybridCLRBuildProfile profile)
        {
            _profile = new AssetInput(profile);
            _settings = HybridCLRBuildFingerprint.SettingsFingerprint(profile);
            CaptureAuthoring(profile);
        }

        internal static HybridCLRBuildInputs Capture(HybridCLRBuildProfile profile) => new(profile);

        internal HybridCLRBuildProfile Reload()
        {
            // Native builds can unload SOs; a retained managed wrapper is not an input authority.
            var profile = _profile.Reload<HybridCLRBuildProfile>();
            HybridCLRResourcePublisher.ValidateResourceInputs(profile);
            if (HybridCLRBuildFingerprint.SettingsFingerprint(profile) != _settings)
            {
                throw new InvalidDataException("构建期间已保存的 HybridCLR 执行输入或原生设置发生变化。");
            }
            foreach (var input in _authoring ?? Array.Empty<AssetInput>())
            {
                input.Reload<UnityEngine.Object>();
            }
            return profile;
        }

        // 仅在本工具即将更改自有 Entries 时解除旧快照；官方构建结束后立即冻结其真实结果。
        internal void BeginResourceWrite()
        {
            Reload();
            _authoring = null;
        }

        internal void CaptureAuthoring(HybridCLRBuildProfile profile)
        {
            var settings = profile.addressableSettings;
            _authoring = settings.groups.Where(group => group).Select(group => (UnityEngine.Object)group)
                .Concat(settings.groups.Where(group => group).SelectMany(group => group.Schemas).Where(schema => schema))
                .Prepend(settings).Distinct().Select(asset => new AssetInput(asset)).ToArray();
        }

        private sealed class AssetInput
        {
            private readonly string _guid;
            private readonly long _localId;
            private readonly string _fileHash;
            private readonly string _metaHash;
            private readonly Type _type;
            private readonly JObject _definition;

            internal AssetInput(UnityEngine.Object asset)
            {
                if (!asset || !EditorUtility.IsPersistent(asset) || EditorUtility.IsDirty(asset) ||
                    !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out _guid, out _localId))
                {
                    throw new InvalidDataException("HybridCLR 输入必须已经保存、无未保存改动，并具有稳定的 GUID 和本地文件 ID。");
                }
                var path = AssetDatabase.GetAssetPath(asset);
                _type = asset.GetType();
                _fileHash = FileHash(path);
                _metaHash = FileHash(path + ".meta");
                _definition = Definition(asset);
            }

            internal T Reload<T>() where T : UnityEngine.Object
            {
                var path = AssetDatabase.GUIDToAssetPath(_guid);
                if (string.IsNullOrEmpty(path) || !File.Exists(path) || FileHash(path) != _fileHash || FileHash(path + ".meta") != _metaHash)
                {
                    throw new InvalidDataException("冻结的 HybridCLR 输入已移除，或其磁盘内容已变化。");
                }
                var asset = AssetDatabase.LoadAllAssetsAtPath(path).OfType<T>().SingleOrDefault(value =>
                    value && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long id) && guid == _guid && id == _localId);
                if (!asset || !EditorUtility.IsPersistent(asset) || asset.GetType() != _type)
                {
                    throw new InvalidDataException("冻结的 HybridCLR 输入标识或类型已变化：" + path);
                }
                if (EditorUtility.IsDirty(asset))
                {
                    throw new InvalidDataException("冻结的 HybridCLR 输入有未保存的改动：" + path);
                }
                var definition = Definition(asset);
                if (!JToken.DeepEquals(_definition, definition))
                {
                    throw new InvalidDataException($"冻结的 HybridCLR 输入在内存中的定义已变化：{path}（{FirstDifference(_definition, definition)}）。");
                }
                return asset;
            }

            private static string FileHash(string path)
            {
                HybridCLRBuildBaseline.RejectLinks(path);
                if (!File.Exists(path))
                {
                    throw new InvalidDataException("冻结的 HybridCLR 输入文件或元数据缺失。");
                }
                return HybridCLRManifest.Hash(File.ReadAllBytes(path));
            }

            private static JObject Definition(UnityEngine.Object asset)
            {
                var serialized = JObject.Parse(EditorJsonUtility.ToJson(asset));
                var definition = serialized["MonoBehaviour"] as JObject ?? serialized;
                if (asset is AddressableAssetSettings)
                {
                    FillOfficialProviderDefault(definition, "m_AssetBundleProviderType", typeof(AssetBundleProvider));
                    FillOfficialProviderDefault(definition, "m_BundledAssetProviderType", typeof(BundledAssetProvider));
                }
                var references = new JObject();
                using var data = new SerializedObject(asset);
                using var property = data.GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference)
                    {
                        continue;
                    }
                    var token = definition.SelectToken(property.propertyPath.Replace(".Array.data[", "["));
                    var value = property.objectReferenceValue;
                    JToken identity;
                    if (!value)
                    {
                        if (!ReferenceEquals(value, null) || property.objectReferenceInstanceIDValue != 0)
                        {
                            throw new InvalidDataException("序列化的 HybridCLR 输入引用已失效。");
                        }
                        identity = JValue.CreateNull();
                    }
                    else
                    {
                        if (!EditorUtility.IsPersistent(value) || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long id))
                        {
                            throw new InvalidDataException("序列化的 HybridCLR 输入引用必须具有持久化标识。");
                        }
                        identity = new JObject { ["guid"] = guid, ["localId"] = id };
                    }
                    // Preserve all reference slots, including native fields omitted by EditorJsonUtility.
                    references[property.propertyPath] = identity;
                    token?.Replace(identity.DeepClone());
                }
                return new JObject { ["definition"] = serialized, ["references"] = references };
            }

            private static void FillOfficialProviderDefault(JObject definition, string field, Type fallback)
            {
                // 冷读时官方会补齐空 Provider。沿用当前 SDK 的程序集名编码，保留自定义和部分填写的值。
                if (definition[field] is not JObject provider || !provider.ContainsKey("m_AssemblyName") || !provider.ContainsKey("m_ClassName") ||
                    !string.IsNullOrEmpty((string)provider["m_AssemblyName"]) || !string.IsNullOrEmpty((string)provider["m_ClassName"]))
                {
                    return;
                }
                var official = new SerializedType { Value = fallback };
                provider["m_AssemblyName"] = official.AssemblyName;
                provider["m_ClassName"] = official.ClassName;
            }

            private static string FirstDifference(JToken expected, JToken actual)
            {
                if (expected is JObject expectedObject && actual is JObject actualObject)
                {
                    foreach (var property in expectedObject.Properties())
                    {
                        var value = actualObject[property.Name];
                        if (!JToken.DeepEquals(property.Value, value))
                        {
                            return FirstDifference(property.Value, value);
                        }
                    }
                    return actualObject.Properties().FirstOrDefault(property => expectedObject.Property(property.Name) == null)?.Path ?? expected.Path;
                }
                if (expected is JArray expectedArray && actual is JArray actualArray && expectedArray.Count == actualArray.Count)
                {
                    for (var index = 0; index < expectedArray.Count; index++)
                    {
                        if (!JToken.DeepEquals(expectedArray[index], actualArray[index]))
                        {
                            return FirstDifference(expectedArray[index], actualArray[index]);
                        }
                    }
                }
                return expected.Path;
            }
        }
    }
}
