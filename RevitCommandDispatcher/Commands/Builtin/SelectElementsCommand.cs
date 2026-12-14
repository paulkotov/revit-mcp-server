using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitCommandDispatcher.Exceptions;

namespace RevitCommandDispatcher.Commands.Builtin
{
    /// <summary>
    /// Selects host-model elements by id and, unless <c>zoom</c> is false, zooms the active view to them.
    /// Changes only the UI selection, never the document.
    /// </summary>
    public sealed class SelectElementsCommand : IRevitCommand
    {
        public string Method => "revit.selectElements";
        public bool RequiresTransaction => false;
        public bool RequiresDocument => true;

        public object Execute(UIApplication app, JToken parameters)
        {
            var uiDoc = app.ActiveUIDocument;
            var doc = uiDoc.Document;
            var json = parameters as JObject;
            if (!(json?["elementIds"] is JArray ids) || ids.Count == 0)
                throw new InvalidParamsException("elementIds must be a non-empty array of integers.");

            var found = new List<ElementId>();
            var missing = new List<int>();
            foreach (var token in ids)
            {
                if (token.Type != JTokenType.Integer)
                    throw new InvalidParamsException("elementIds must be integers.");
                var id = new ElementId(token.Value<int>());
                if (doc.GetElement(id) != null)
                    found.Add(id);
                else
                    missing.Add(id.IntegerValue);
            }

            uiDoc.Selection.SetElementIds(found);

            var zoom = json["zoom"]?.Type != JTokenType.Boolean || json["zoom"].Value<bool>();
            var zoomed = false;
            if (zoom && found.Count > 0)
            {
                try
                {
                    uiDoc.ShowElements(found);
                    zoomed = true;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    /* no view can show these elements; the selection still stands */
                }
            }

            return new
            {
                selected = found.Select(id => id.IntegerValue).ToArray(),
                missing = missing.ToArray(),
                zoomed,
                activeView = doc.ActiveView?.Name
            };
        }
    }
}
