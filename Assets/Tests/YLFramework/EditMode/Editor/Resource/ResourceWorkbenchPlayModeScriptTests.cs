using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using YLFramework.Resource;
using Object = UnityEngine.Object;
#if YL_ADDRESSABLES_5
using PlayerBuildScript = UnityEditor.AddressableAssets.Build.DataBuilders.BuildScriptSchemaDriven;
#else
using PlayerBuildScript = UnityEditor.AddressableAssets.Build.DataBuilders.BuildScriptPackedMode;
#endif

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchPlayModeScriptTests
    {
        private const string ConfigNamespace = "http://schemas.datacontract.org/2004/07/UnityEditor.AddressableAssets.Settings";

        [Test]
        public void BinaryXmlIsReadWithoutWritingTheFileAndMalformedRecordsFail()
        {
            WithTemporaryCache(path =>
            {
                byte[] good = BinaryXml(2);
                File.WriteAllBytes(path, good);
                var stamp = File.GetLastWriteTimeUtc(path);
                Assert.That(ResourcePlayModeCache.TryRead(path, out int index), Is.True);
                Assert.That(index, Is.EqualTo(2));
                Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(stamp));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(good));

                AssertRejectedWithoutChange(path, BinaryXml(2, 1));
                AssertRejectedWithoutChange(path, good.Take(good.Length - 3).ToArray());
                AssertRejectedWithoutChange(path, new byte[] { 0x41, 0x43, 0x44, 0x02 });
            });
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(127)]
        [TestCase(128)]
        [TestCase(32767)]
        [TestCase(32768)]
        [TestCase(int.MaxValue)]
        public void BinaryXmlUsesOfficialIntegerRecordsAndStringListEncoding(int index)
        {
            WithTemporaryCache(path =>
            {
                var value = new BinaryXmlConfigModel
                {
                    ActivePlayModeIndex = index,
                    BuildReports = new List<string>
                    {
                        "Library/com.unity.addressables/BuildReports/buildlayout.json",
                        "Library/" + new string('资', 200) + "/buildlayout.json",
                        "",
                        null
                    },
                    LocalLoadSpeed = long.MaxValue,
                    RemoteLoadSpeed = 1024 * 1024,
                    GenerateBuildLayout = true
                };
                byte[] bytes = BinaryXml(writer => new DataContractSerializer(typeof(BinaryXmlConfigModel)).WriteObject(writer, value));
                File.WriteAllBytes(path, bytes);
                Assert.That(ResourcePlayModeCache.TryRead(path, out int actual), Is.True);
                Assert.That(actual, Is.EqualTo(index));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));

                AssertRejectedWithoutChange(path, bytes.Concat(new byte[] { 1 }).ToArray());
                byte[] unsupported = (byte[])bytes.Clone();
                unsupported[unsupported.Length - 1] = 0xff;
                AssertRejectedWithoutChange(path, unsupported);
            });
        }

        [Test]
        public void BinaryXmlIgnoresNamesFromOtherNamespacesAndNestedElements()
        {
            WithTemporaryCache(path =>
            {
                byte[] topLevel = BinaryXml(writer =>
                {
                    writer.WriteStartElement("config", "ProjectConfigData.ConfigSaveData", ConfigNamespace);
                    writer.WriteElementString("activePlayModeIndex", "urn:other", "99");
                    writer.WriteStartElement("buildReports", ConfigNamespace);
                    writer.WriteElementString("activePlayModeIndex", ConfigNamespace, "98");
                    writer.WriteEndElement();
                    writer.WriteStartElement("config", "activePlayModeIndex", ConfigNamespace);
                    writer.WriteValue(17);
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                });
                File.WriteAllBytes(path, topLevel);
                Assert.That(ResourcePlayModeCache.TryRead(path, out int index), Is.True);
                Assert.That(index, Is.EqualTo(17));

                AssertRejectedWithoutChange(path, BinaryXml());
                AssertRejectedWithoutChange(path, BinaryXml(-1));
                AssertRejectedWithoutChange(path, BinaryXml(writer =>
                {
                    writer.WriteStartElement("ProjectConfigData.ConfigSaveData", "urn:other");
                    writer.WriteElementString("activePlayModeIndex", "urn:other", "2");
                    writer.WriteEndElement();
                }));
            });
        }

        [Test]
        public void LegacyNrBfReadingRequiresTheOfficialClassAndACompleteRecord()
        {
            WithTemporaryCache(path =>
            {
                const string configType = "UnityEditor.AddressableAssets.Settings.ProjectConfigData+ConfigSaveData";
                byte[] good = LegacyConfig(configType, 3);
                File.WriteAllBytes(path, good);
                Assert.That(ResourcePlayModeCache.TryRead(path, out int index), Is.True);
                Assert.That(index, Is.EqualTo(3));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(good));

                AssertRejectedWithoutChange(path, LegacyConfig("Example.NotTheOfficialConfig", 3));
                AssertRejectedWithoutChange(path, good.Take(good.Length - 1).ToArray());
                AssertRejectedWithoutChange(path, good.Concat(new byte[] { 0 }).ToArray());
            });
        }

        [Test]
        public void InstalledPackageReadsOnlyItsSupportedCacheFormats()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly);
            Assert.That(package, Is.Not.Null);
            bool supportsBinaryXml = package.version != "1.29.0";
            const string configType = "UnityEditor.AddressableAssets.Settings.ProjectConfigData+ConfigSaveData";
            WithTemporaryCache(path =>
            {
                byte[] legacy = LegacyConfig(configType, 3);
                File.WriteAllBytes(path, legacy);
                Assert.That(ResourcePlayModeCache.TryReadInstalledFormat(path, out int index), Is.True);
                Assert.That(index, Is.EqualTo(3));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(legacy));

                byte[] binaryXml = BinaryXml(2);
                File.WriteAllBytes(path, binaryXml);
                Assert.That(ResourcePlayModeCache.TryReadInstalledFormat(path, out index), Is.EqualTo(supportsBinaryXml));
                Assert.That(index, Is.EqualTo(supportsBinaryXml ? 2 : -1));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(binaryXml));

                Assert.That(ResourcePlayModeCache.TryRead(path, out index), Is.True);
                Assert.That(index, Is.EqualTo(2));
            });
        }

        [Test]
        public void OfficialSwitchWritesReadableCacheAndPreservesTheSettingsAsset()
        {
            Assert.That(AddressableAssetSettingsDefaultObject.SettingsExists, Is.True, "The isolated test host must prepare default Addressables settings.");
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            Assert.That(ResourcePlayModeScripts.IsProjectDefault(settings), Is.True);
            var cachePath = ResourcePlayModeScripts.CachePath;
            byte[] priorCache = File.Exists(cachePath) ? File.ReadAllBytes(cachePath) : null;
            var priorStamp = File.GetLastWriteTimeUtc(cachePath);
            var localCache = typeof(ProjectConfigData).GetField("s_Data", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(localCache, Is.Not.Null);
            object priorState = localCache.GetValue(null);
            var foreign = ScriptableObject.CreateInstance<AddressableAssetSettings>();
            int notifications = 0;
            void OnChanged(AddressableAssetSettings sender, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (sender == settings && change == AddressableAssetSettings.ModificationEvent.ActivePlayModeScriptChanged)
                {
                    notifications++;
                }
            }

            try
            {
                localCache.SetValue(null, null);
                // 使用非空官方报告列表覆盖 1.29 的引用及字符串数组记录。
                ProjectConfigData.AddBuildReportFilePath("Library/YLWorkbenchTests/official-build-layout.json");
                var builders = settings.DataBuilders;
                int fast = builders.FindIndex(value => value is BuildScriptFastMode);
                int packedPlay = builders.FindIndex(value => value is BuildScriptPackedPlayMode);
                Assert.That(fast, Is.GreaterThanOrEqualTo(0));
                Assert.That(packedPlay, Is.GreaterThanOrEqualTo(0));

                int previousIndex = settings.ActivePlayModeDataBuilderIndex;
                int target = previousIndex == packedPlay ? fast : packedPlay;
                string settingsPath = AssetDatabase.GetAssetPath(settings);
                byte[] settingsBytes = File.ReadAllBytes(settingsPath);
                byte[] settingsMeta = File.ReadAllBytes(settingsPath + ".meta");
                bool dirty = EditorUtility.IsDirty(settings);
                int playerBuilder = settings.ActivePlayerDataBuilderIndex;
                string profile = settings.activeProfileId;
                var buildTarget = EditorUserBuildSettings.activeBuildTarget;

                AddressableAssetSettings.OnModificationGlobal += OnChanged;
                Assert.That(ResourcePlayModeScripts.Switch(foreign, builders[target], out string foreignError),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Rejected));
                Assert.That(foreignError, Is.Not.Empty);
                Assert.That(ResourcePlayModeScripts.Switch(settings, builders[playerBuilder], out string playerError),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Rejected));
                Assert.That(playerError, Is.Not.Empty);
                Assert.That(notifications, Is.Zero);

                using (var locked = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.That(ResourcePlayModeScripts.Switch(settings, builders[target], out string saveError),
                        Is.EqualTo(ResourcePlayModeScripts.SwitchResult.SaveUnconfirmed));
                    Assert.That(saveError, Does.Contain("Play Mode Script").And.Contain("重新选择同一选项"));
                    Assert.That(settings.ActivePlayModeDataBuilderIndex, Is.EqualTo(target),
                        "The official setter changes its live index before writing the file.");
                    Assert.That(ResourcePlayModeCache.TryReadInstalledFormat(cachePath, out int stillSaved), Is.True);
                    Assert.That(stillSaved, Is.EqualTo(previousIndex));
                    Assert.That(notifications, Is.Zero);
                }

                Assert.That(ResourcePlayModeScripts.Switch(settings, builders[target], out string error),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Saved), error);
                Assert.That(ResourcePlayModeCache.TryReadInstalledFormat(cachePath, out int saved), Is.True);
                Assert.That(saved, Is.EqualTo(target));
                Assert.That(notifications, Is.EqualTo(1));

                var actualCache = File.ReadAllBytes(cachePath);
                var anchor = new DateTime(2022, 3, 1, 12, 0, 0, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(cachePath, anchor);
                var button = ResourcePlayModeScripts.CreateButton(() => settings);
                Assert.That(button.text, Is.EqualTo(target == fast
                    ? "Use Asset Database (fastest)" : "Use Existing Build (requires built groups)"));
                Assert.That(ResourcePlayModeScripts.Switch(settings, builders[target], out error),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Saved), error);
                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(File.GetLastWriteTimeUtc(cachePath), Is.EqualTo(anchor));
                Assert.That(File.ReadAllBytes(cachePath), Is.EqualTo(actualCache));
                // Exercise the inverse mismatch as well: the saved index matches the target, but the live index does not.
                ProjectConfigData.ActivePlayModeIndex = previousIndex;
                File.WriteAllBytes(cachePath, actualCache);
                Assert.That(ResourcePlayModeScripts.Switch(settings, builders[target], out error),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Saved), error);
                Assert.That(settings.ActivePlayModeDataBuilderIndex, Is.EqualTo(target));
                Assert.That(notifications, Is.EqualTo(2));
                Assert.That(settings.ActivePlayerDataBuilderIndex, Is.EqualTo(playerBuilder));
                Assert.That(settings.activeProfileId, Is.EqualTo(profile));
                Assert.That(EditorUserBuildSettings.activeBuildTarget, Is.EqualTo(buildTarget));
                Assert.That(EditorUtility.IsDirty(settings), Is.EqualTo(dirty));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBytes));
                Assert.That(File.ReadAllBytes(settingsPath + ".meta"), Is.EqualTo(settingsMeta));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= OnChanged;
                Object.DestroyImmediate(foreign);
                localCache.SetValue(null, priorState);
                if (priorCache == null)
                {
                    File.Delete(cachePath);
                }
                else
                {
                    File.WriteAllBytes(cachePath, priorCache);
                    File.SetLastWriteTimeUtc(cachePath, priorStamp);
                }
            }
        }

        [UnityTest]
        public IEnumerator SelectedDerivedBuilderAppearsInThePlayMenuWithoutPassiveCallbacks()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            Assert.That(settings, Is.Not.Null);
            var builders = settings.DataBuilders;
            string cachePath = ResourcePlayModeScripts.CachePath;
            byte[] previousCache = File.Exists(cachePath) ? File.ReadAllBytes(cachePath) : null;
            var previousStamp = File.GetLastWriteTimeUtc(cachePath);
            var builder = ScriptableObject.CreateInstance<PlayCapablePlayerBuilder>();
            PlayModeTestWindow window = null;
            try
            {
                builder.name = "自定义播放脚本资产";
                int index = builders.Count;
                builders.Add(builder);
#if YL_ADDRESSABLES_5
                byte[] cache = BinaryXml(index);
#else
                const string ConfigType = "UnityEditor.AddressableAssets.Settings.ProjectConfigData+ConfigSaveData";
                byte[] cache = LegacyConfig(ConfigType, index);
#endif
                File.WriteAllBytes(cachePath, cache);
                bool isSettingsDirty = EditorUtility.IsDirty(settings);

                window = ScriptableObject.CreateInstance<PlayModeTestWindow>();
                var button = ResourcePlayModeScripts.CreateButton(() => settings);
                window.rootVisualElement.Add(button);
                window.Show();
                var deadline = EditorApplication.timeSinceStartup + 10;
                while (!(button.layout.width > 0 && ResourcePlayModeScripts.CanSwitch(settings)) &&
                    EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                }

                Assert.That(button.layout.width, Is.GreaterThan(0));
                Assert.That(ResourcePlayModeScripts.CanSwitch(settings), Is.True);
                ResourcePlayModeScripts.Refresh(button);
                Assert.That(button.text, Does.Contain(builder.name));
                Assert.That(builder.CapabilityChecks, Is.Zero);
                Assert.That(builder.NameReads, Is.Zero);
                Assert.That(File.ReadAllBytes(cachePath), Is.EqualTo(cache));
                Assert.That(EditorUtility.IsDirty(settings), Is.EqualTo(isSettingsDirty));

                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
                var menu = button.panel.visualTree.Q("workbench-menu");
                Assert.That(menu, Is.Not.Null);
                var item = menu.Query<VisualElement>(className: "yl-workbench-menu-row").ToList().Single(row =>
                    row.Q<Label>(className: "yl-workbench-menu-caption")?.text == PlayCapablePlayerBuilder.MenuName);
                Assert.That(item.enabledInHierarchy, Is.True);
                Assert.That(item.tooltip, Is.Null.Or.Empty);
                Assert.That(builder.CapabilityChecks, Is.EqualTo(1));
                Assert.That(builder.NameReads, Is.EqualTo(1));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }

                builders.Remove(builder);
                Object.DestroyImmediate(builder);
                if (previousCache == null)
                {
                    File.Delete(cachePath);
                }
                else
                {
                    File.WriteAllBytes(cachePath, previousCache);
                    File.SetLastWriteTimeUtc(cachePath, previousStamp);
                }
            }
        }

        private sealed class PlayCapablePlayerBuilder : PlayerBuildScript
        {
            internal const string MenuName = "Custom/Play Mode";

            internal int CapabilityChecks
            {
                get; private set;
            }

            internal int NameReads
            {
                get; private set;
            }

            public override string Name
            {
                get
                {
                    NameReads++;
                    return MenuName;
                }
            }

            public override bool CanBuildData<T>()
            {
                CapabilityChecks++;
                return typeof(T) == typeof(AddressablesPlayModeBuildResult) || base.CanBuildData<T>();
            }
        }

        private sealed class PlayModeTestWindow : EditorWindow
        {
        }

        private static void WithTemporaryCache(Action<string> check)
        {
            string path = Path.Combine("Library", "YLWorkbenchPlayMode-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                Assert.That(ResourcePlayModeCache.TryRead(path, out _), Is.False);
                Assert.That(File.Exists(path), Is.False);
                check(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static void AssertRejectedWithoutChange(string path, byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            var stamp = File.GetLastWriteTimeUtc(path);
            Assert.That(ResourcePlayModeCache.TryRead(path, out _), Is.False);
            Assert.That(File.GetLastWriteTimeUtc(path), Is.EqualTo(stamp));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
        }

        private static byte[] BinaryXml(params int[] indices) => BinaryXml(writer =>
        {
            writer.WriteStartElement("ProjectConfigData.ConfigSaveData", ConfigNamespace);
            writer.WriteStartElement("buildReports", ConfigNamespace);
            writer.WriteElementString("activePlayModeIndex", ConfigNamespace, "99");
            writer.WriteEndElement();
            foreach (int index in indices)
            {
                writer.WriteElementString("activePlayModeIndex", ConfigNamespace, index.ToString(CultureInfo.InvariantCulture));
            }

            writer.WriteEndElement();
        });

        private static byte[] BinaryXml(Action<XmlDictionaryWriter> write)
        {
            using var stream = new MemoryStream();
            byte[] header = { 0x41, 0x43, 0x44, 0x01 };
            stream.Write(header, 0, header.Length);
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(stream, null, null, false))
            {
                write(writer);
            }

            return stream.ToArray();
        }

        [DataContract(Name = "ProjectConfigData.ConfigSaveData", Namespace = ConfigNamespace)]
        private sealed class BinaryXmlConfigModel
        {
            [DataMember(Name = "activePlayModeIndex")]
            public int ActivePlayModeIndex
            {
                get; set;
            }

            [DataMember(Name = "buildReports")]
            public List<string> BuildReports
            {
                get; set;
            }

            [DataMember(Name = "generateBuildLayout")]
            public bool GenerateBuildLayout
            {
                get; set;
            }

            [DataMember(Name = "localLoadSpeedInternal")]
            public long LocalLoadSpeed
            {
                get; set;
            }

            [DataMember(Name = "remoteLoadSpeedInternal")]
            public long RemoteLoadSpeed
            {
                get; set;
            }
        }

        private static byte[] LegacyConfig(string type, int index)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write((byte)0); // SerializedStreamHeader, root 1 and version 1.0.
            writer.Write(1);
            writer.Write(-1);
            writer.Write(1);
            writer.Write(0);
            writer.Write((byte)12); // BinaryLibrary.
            writer.Write(2);
            writer.Write("Unity.Addressables.Editor, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null");
            const string reportFormatType = "UnityEditor.AddressableAssets.Settings.ProjectConfigData+ReportFileFormat";
            writer.Write((byte)5); // ClassWithMembersAndTypes.
            writer.Write(1);
            writer.Write(type);
            string[] fields =
            {
                "postProfilerEventsInternal", "localLoadSpeedInternal", "remoteLoadSpeedInternal",
                "hierarchicalSearchInternal", "activePlayModeIndex", "hideSubObjectsInGroupView",
                "showGroupsAsHierarchy", "generateBuildLayout", "buildLayoutReportFileFormat", "buildReports"
            };
            writer.Write(fields.Length);
            foreach (string field in fields)
            {
                writer.Write(field);
            }

            writer.Write(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 4, 3 }); // Primitive, class, system class.
            writer.Write(new byte[] { 1, 9, 9, 1, 8, 1, 1, 1 }); // Boolean, Int64 and Int32.
            writer.Write(reportFormatType);
            writer.Write(2);
            writer.Write("System.Collections.Generic.List\u00601[[System.String, mscorlib]]");
            writer.Write(2);
            writer.Write(false);
            writer.Write(10L);
            writer.Write(1L);
            writer.Write(true);
            writer.Write(index);
            writer.Write(false);
            writer.Write(false);
            writer.Write(false);
            writer.Write((byte)5); // Enum value boxed as its own class.
            writer.Write(-3);
            writer.Write(reportFormatType);
            writer.Write(1);
            writer.Write("value__");
            writer.Write((byte)0);
            writer.Write((byte)8);
            writer.Write(2);
            writer.Write(1);
            writer.Write((byte)10); // Null report list.
            writer.Write((byte)11); // MessageEnd.
            return stream.ToArray();
        }
    }

    [Category("YL.Special.ResourceCurrent")]
    [Category("YL.NativeGraphics")]
    public sealed class ResourceWorkbenchPlayModeContentTests
    {
        private bool _restore;
        private bool _previousPlayOptionsEnabled;
        private EnterPlayModeOptions _previousPlayOptions;
        private FieldInfo _localCache;
        private object _previousCacheState;
        private byte[] _previousCacheBytes;
        private DateTime _previousCacheStamp;
        private string _previousRuntimeDataPath;
        private string _previousRuntimeBuildLog;

        [SetUp]
        public void SetUp()
        {
            Assert.That(Application.isBatchMode, Is.True, "Only the isolated batch host may build fixture content.");
            Assert.That((string)JObject.Parse(File.ReadAllText(".yl-owner.json"))["kind"], Is.EqualTo("Host"));

            _previousPlayOptionsEnabled = EditorSettings.enterPlayModeOptionsEnabled;
            _previousPlayOptions = EditorSettings.enterPlayModeOptions;
            _previousRuntimeDataPath = ReadPreference(Addressables.kAddressablesRuntimeDataPath);
            _previousRuntimeBuildLog = ReadPreference(Addressables.kAddressablesRuntimeBuildLogPath);
            _localCache = typeof(ProjectConfigData).GetField("s_Data", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(_localCache, Is.Not.Null);
            _previousCacheState = _localCache.GetValue(null);
            string cachePath = ResourcePlayModeScripts.CachePath;
            _previousCacheBytes = File.Exists(cachePath) ? File.ReadAllBytes(cachePath) : null;
            _previousCacheStamp = File.GetLastWriteTimeUtc(cachePath);
            _restore = true;

            try
            {
                _localCache.SetValue(null, null);
                BuildRepresentativeContent();
                EditorSettings.enterPlayModeOptionsEnabled = true;
                EditorSettings.enterPlayModeOptions = _previousPlayOptions | EnterPlayModeOptions.DisableDomainReload;
            }
            catch
            {
                RestoreEditorPreferences();
                throw;
            }
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (Application.isPlaying)
            {
                yield return new ExitPlayMode();
            }

            RestoreEditorPreferences();
        }

        [UnityTest]
        public IEnumerator WorkbenchFastAndPackedModesLoadTheSameResourceThroughDifferentProviders()
        {
            var settings = AddressableAssetSettingsDefaultObject.GetSettings(false);
            var fast = settings.DataBuilders.Find(value => value is BuildScriptFastMode);
            var packed = settings.DataBuilders.Find(value => value is BuildScriptPackedPlayMode);
            Assert.That(fast, Is.Not.Null);
            Assert.That(packed, Is.Not.Null);
            AssertMissingPackedContentReportsTheOfficialError(settings, (BuildScriptPackedPlayMode)packed);

            AddressablesPlayModeBuildResult playResult = null;
            int playBuilds = 0;
            void ObservePlayBuild(AddressableAssetBuildResult result)
            {
                if (result is AddressablesPlayModeBuildResult play)
                {
                    playResult = play;
                    playBuilds++;
                }
            }

            BuildScript.buildCompleted += ObservePlayBuild;
            try
            {
                Assert.That(ResourcePlayModeScripts.Switch(settings, fast, out string error),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Saved), error);
                yield return new EnterPlayMode(false);
                Assert.That(playBuilds, Is.EqualTo(1));
                Assert.That(playResult.OutputPath, Is.Empty);
                string settingsGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings));
                Assert.That(ReadPreference(Addressables.kAddressablesRuntimeDataPath), Is.EqualTo("GUID:" + settingsGuid));
                yield return VerifyRepresentativeResource(".AssetDatabaseProvider");

                // 1.29 进入编辑模式后会通过 delayCall 请求下一次初始化。
                bool editModeSettled = false;
                void MarkEditorTurn() => editModeSettled = true;
                void ObserveExit(PlayModeStateChange state)
                {
                    if (state == PlayModeStateChange.EnteredEditMode)
                    {
                        EditorApplication.delayCall += MarkEditorTurn;
                    }
                }

                EditorApplication.playModeStateChanged += ObserveExit;
                try
                {
                    yield return new ExitPlayMode();
                    yield return WaitFor(() => editModeSettled);
                }
                finally
                {
                    EditorApplication.playModeStateChanged -= ObserveExit;
                    EditorApplication.delayCall -= MarkEditorTurn;
                }

                Assert.That(ResourcePlayModeScripts.Switch(settings, packed, out error),
                    Is.EqualTo(ResourcePlayModeScripts.SwitchResult.Saved), error);
                yield return new EnterPlayMode(false);
                Assert.That(playBuilds, Is.EqualTo(2));
                Assert.That(playResult.OutputPath, Does.EndWith("/settings.json"));
                Assert.That(ReadPreference(Addressables.kAddressablesRuntimeDataPath),
                    Is.EqualTo("{UnityEngine.AddressableAssets.Addressables.RuntimePath}/settings.json"));
                yield return VerifyRepresentativeResource(".BundledAssetProvider");
                yield return new ExitPlayMode();
            }
            finally
            {
                BuildScript.buildCompleted -= ObservePlayBuild;
            }
        }

        private static IEnumerator VerifyRepresentativeResource(string providerSuffix)
        {
            const string address = "ownership/message";
            using var startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false);
            using var start = startup.StartAsync();
            yield return WaitFor(() => start.IsDone);
            var resources = start.TakeResult().Resources;

            var locations = Addressables.LoadResourceLocationsAsync(address, typeof(TextAsset));
            try
            {
                yield return WaitFor(() => locations.IsDone);
                Assert.That(locations.Status, Is.EqualTo(AsyncOperationStatus.Succeeded), locations.OperationException?.Message);
                Assert.That(locations.Result.Count, Is.EqualTo(1));
                Assert.That(locations.Result[0].ProviderId, Does.EndWith(providerSuffix));
            }
            finally
            {
                Addressables.Release(locations);
            }

            using (var load = resources.AcquireAssetAsync<TextAsset>(address))
            {
                yield return WaitFor(() => load.IsDone);
                using var lease = load.TakeResult();
                Assert.That(lease.Asset.text, Is.EqualTo("official addressables content"));
            }

            using var stop = startup.StopAsync();
            yield return WaitFor(() => stop.IsDone);
            Assert.That(stop.TakeResult(), Is.True);
        }

        private static IEnumerator WaitFor(Func<bool> condition)
        {
            double deadline = EditorApplication.timeSinceStartup + 30;
            while (!condition() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(condition(), Is.True, "The resource operation did not finish within 30 seconds.");
        }

        private static void AssertMissingPackedContentReportsTheOfficialError(AddressableAssetSettings settings, BuildScriptPackedPlayMode packed)
        {
            string path = Path.GetFullPath(Path.Combine(Addressables.BuildPath, "settings.json"));
            string library = Path.GetFullPath("Library") + Path.DirectorySeparatorChar;
            Assert.That(path.StartsWith(library, StringComparison.OrdinalIgnoreCase), Is.True);
            Assert.That(File.Exists(path), Is.True, "The test needs the just-built official settings file.");
            string hiddenPath = path + ".yl-workbench-" + Guid.NewGuid().ToString("N");
            File.Move(path, hiddenPath);
            try
            {
                var missing = packed.BuildData<AddressablesPlayModeBuildResult>(new AddressablesDataBuilderInput(settings));
                Assert.That(missing.Error, Does.Contain("Player content must be built before entering play mode"));
            }
            finally
            {
                File.Move(hiddenPath, path);
            }
        }

        private static void BuildRepresentativeContent()
        {
            // The Special suite provides this fixture. Resolving it here also lets the reader tests compile on their own.
            var type = typeof(ResourceWorkbenchPlayModeContentTests).Assembly.GetType(
                "YLFramework.Tests.Resource.ResourceAddressablesTestContent", throwOnError: true);
            var build = type.GetMethod("BuildForConsumers", BindingFlags.Public | BindingFlags.Static);
            try
            {
                build.Invoke(null, null);
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }

        private void RestoreEditorPreferences()
        {
            if (!_restore)
            {
                return;
            }

            _restore = false;
            EditorSettings.enterPlayModeOptions = _previousPlayOptions;
            EditorSettings.enterPlayModeOptionsEnabled = _previousPlayOptionsEnabled;
            RestorePreference(Addressables.kAddressablesRuntimeDataPath, _previousRuntimeDataPath);
            RestorePreference(Addressables.kAddressablesRuntimeBuildLogPath, _previousRuntimeBuildLog);
            _localCache.SetValue(null, _previousCacheState);
            string cachePath = ResourcePlayModeScripts.CachePath;
            if (_previousCacheBytes == null)
            {
                File.Delete(cachePath);
            }
            else
            {
                File.WriteAllBytes(cachePath, _previousCacheBytes);
                File.SetLastWriteTimeUtc(cachePath, _previousCacheStamp);
            }
        }

#if YL_ADDRESSABLES_5
        private static string ReadPreference(string key)
        {
            // SessionState 没有 HasKey。用两个不同默认值区分缺项与已保存的空字符串。
            var value = SessionState.GetString(key, "");
            return value == SessionState.GetString(key, "?") ? value : null;
        }

        private static void RestorePreference(string key, string value)
        {
            if (value == null)
            {
                SessionState.EraseString(key);
            }
            else
            {
                SessionState.SetString(key, value);
            }
        }
#else
        private static string ReadPreference(string key) => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;

        private static void RestorePreference(string key, string value)
        {
            if (value == null)
            {
                PlayerPrefs.DeleteKey(key);
            }
            else
            {
                PlayerPrefs.SetString(key, value);
            }
        }
#endif
    }
}
