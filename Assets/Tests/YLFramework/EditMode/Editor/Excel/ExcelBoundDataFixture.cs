using System;
using System.Reflection;
using YLFramework.DataAssets;
using YLFramework.Excel;

namespace YLFramework.Tests.Extensions.Data
{
    public sealed class ExcelBoundDataFixture : ScriptableObjectData
    {
        public int power;
        [Flavor] public string flavor;
        [NonSerialized] public Action ExportingFlavor;

        private sealed class FlavorAttribute : CustomExcelFieldImportAndExport
        {
            public override object Import(object owner, object value, ExcelFieldsType type) => Convert.ToString(value);

            public override object Export(object owner, object value, ExcelFieldsType type)
            {
                ((ExcelBoundDataFixture)owner).ExportingFlavor?.Invoke();
                return value;
            }

            public override void SetValue(object owner, FieldInfo field, object value) => field.SetValue(owner, value);
        }
    }
}
