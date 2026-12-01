using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchExtensionTests
    {
        private const string SettingsPath = "Assets/Settings.asset";
        private const string DefaultGroupPath = "Assets/Default.asset";
        private const string PrivateDetail = "key-do-not-show";

        [Test]
        public void ConstructionTitleInspectionRenderingAndDisposalAreIndependentlyIsolated()
        {
            HealthyExtension.Created = 0;
            HealthyExtension.Disposed = 0;
            FaultyDisposeExtension.Disposed = 0;

            var types = new[]
            {
                typeof(FaultyConstructionExtension),
                typeof(FaultyTitleExtension),
                typeof(FaultyInspectionExtension),
                typeof(FaultyDisposeExtension),
                typeof(HealthyExtension)
            };
            using var host = new ResourceWorkbenchExtensionHost(types);
            var failed = new List<string>();
            var rendered = new List<string>();
            var context = new ResourceWorkbenchDeliveryContext(SettingsPath, DefaultGroupPath);

            host.Inspect(default, (_, _, _) => Assert.Fail("Unexpected report."), failed.Add);
            Assert.That(failed, Is.Empty);
            Assert.That(HealthyExtension.Created, Is.Zero);

            for (var refresh = 0; refresh < 2; refresh++)
            {
                host.Inspect(context, (title, rows, notices) =>
                {
                    if (title == FaultyDisposeExtension.CardTitle)
                    {
                        throw new InvalidOperationException(PrivateDetail);
                    }
                    Assert.That(title, Is.EqualTo(HealthyExtension.CardTitle));
                    Assert.That(rows.Count, Is.EqualTo(1));
                    Assert.That(rows[0].Label, Is.EqualTo(SettingsPath));
                    Assert.That(rows[0].AssetPath, Is.EqualTo(DefaultGroupPath));
                    Assert.That(notices, Is.Empty);
                    rendered.Add(title);
                }, failed.Add);
            }

            Assert.That(HealthyExtension.Created, Is.EqualTo(1));
            Assert.That(failed, Is.EqualTo(new[]
            {
                nameof(FaultyConstructionExtension), nameof(FaultyTitleExtension), nameof(FaultyInspectionExtension),
                nameof(FaultyDisposeExtension), nameof(FaultyConstructionExtension), nameof(FaultyTitleExtension),
                nameof(FaultyInspectionExtension), nameof(FaultyDisposeExtension)
            }));
            Assert.That(rendered, Is.EqualTo(new[] { HealthyExtension.CardTitle, HealthyExtension.CardTitle }));

            host.Dispose();
            Assert.That(FaultyDisposeExtension.Disposed, Is.EqualTo(1));
            Assert.That(HealthyExtension.Disposed, Is.EqualTo(1));
            host.Dispose();
            Assert.That(FaultyDisposeExtension.Disposed, Is.EqualTo(1));
            Assert.That(HealthyExtension.Disposed, Is.EqualTo(1));
        }

        private sealed class FaultyConstructionExtension : IResourceWorkbenchExtension
        {
            public string Title => PrivateDetail;

            public FaultyConstructionExtension()
            {
                throw new InvalidOperationException(PrivateDetail);
            }

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
            }
        }

        private sealed class FaultyTitleExtension : IResourceWorkbenchExtension
        {
            public string Title => throw new InvalidOperationException(PrivateDetail);

            public FaultyTitleExtension()
            {
            }

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                report.AddRow("部分行", PrivateDetail, HelpBoxMessageType.Info);
            }
        }

        private sealed class FaultyInspectionExtension : IResourceWorkbenchExtension
        {
            public string Title => "部分报告";

            public FaultyInspectionExtension()
            {
            }

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                report.AddBuildNotice(PrivateDetail, HelpBoxMessageType.Warning);
                throw new InvalidOperationException(PrivateDetail);
            }
        }

        private sealed class FaultyDisposeExtension : IResourceWorkbenchExtension, IDisposable
        {
            internal const string CardTitle = "用于模拟渲染失败";
            internal static int Disposed
            {
                get;
                set;
            }

            public string Title => CardTitle;

            public FaultyDisposeExtension()
            {
            }

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                report.AddRow("不会显示的行", PrivateDetail, HelpBoxMessageType.Warning);
            }

            public void Dispose()
            {
                Disposed++;
                throw new InvalidOperationException(PrivateDetail);
            }
        }

        private sealed class HealthyExtension : IResourceWorkbenchExtension, IDisposable
        {
            internal const string CardTitle = "正常报告";
            internal static int Created
            {
                get;
                set;
            }
            internal static int Disposed
            {
                get;
                set;
            }

            public string Title => CardTitle;

            public HealthyExtension()
            {
                Created++;
            }

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                report.AddRow(context.SettingsAssetPath, "已检查", HelpBoxMessageType.None, context.ConfirmedDefaultGroupAssetPath);
            }

            public void Dispose()
            {
                Disposed++;
            }
        }
    }
}
