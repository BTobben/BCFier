using System.Web.Script.Serialization;

namespace Bcfier.OpenBim.Revit2024
{
    internal static class Json
    {
        internal static JavaScriptSerializer Create()
        {
            return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 64 };
        }
    }
}
