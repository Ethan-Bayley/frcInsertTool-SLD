using System;
using System.Collections.Generic;

namespace FrcInsert.Core
{
    /// <summary>Parts the add-in provides itself (no library file needed).</summary>
    public static class Builtins
    {
        public const string BearingId = "frc-bearing";

        /// <summary>
        /// The bearing builder: one equation-driven master (built by the add-in) whose global variables are set
        /// per configuration. All lengths in the selection are millimetres.
        /// </summary>
        public static CatalogPart Bearing()
        {
            CatalogParameter Num(string key, string label, string drives, double def, double min, double max) => new CatalogParameter
            {
                Key = key, Label = label, Type = ParamType.Number, Unit = "mm", Drives = drives,
                Default = def, Min = min, Max = max,
            };
            var part = new CatalogPart
            {
                Id = BearingId,
                Name = "Bearing builder (any size)",
                Vendor = "Built in",
                Category = "Motion/Bearings",
                Tags = new List<string> { "bearing", "ball bearing", "flanged", "hex", "608", "6205", "fr8", "gobilda", "custom" },
                Mode = PartMode.Parametric,
                File = "builtin:bearing",
                Builtin = "bearing",
                Connectors = new List<CatalogConnector> { new CatalogConnector { Name = "Face" } },
            };
            part.Parameters.Add(new CatalogParameter { Key = "Code", Label = "Code", Type = ParamType.String });
            var bore = new CatalogParameter { Key = "Bore", Label = "Bore", Type = ParamType.Enum, Options = { "Round", "Hex" }, DefaultOption = "Round" };
            bore.OptionValues["Round"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Hex"] = "0" };
            bore.OptionValues["Hex"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Hex"] = "1" };
            part.Parameters.Add(bore);
            part.Parameters.Add(Num("ID", "Bore size", "ID@GlobalVariables", 8, 0.5, 300));
            part.Parameters.Add(Num("OD", "Outer diameter", "OD@GlobalVariables", 22, 1, 400));
            part.Parameters.Add(Num("Width", "Width", "W@GlobalVariables", 7, 0.5, 150));
            part.Parameters.Add(new CatalogParameter { Key = "Flanged", Label = "Flanged", Type = ParamType.Boolean, Drives = "Flanged@GlobalVariables", Options = { "true", "false" }, DefaultOption = "false" });
            part.Parameters.Add(Num("FlangeOD", "Flange diameter", "FlangeOD@GlobalVariables", 25, 1, 450));
            part.Parameters.Add(Num("FlangeWidth", "Flange width", "FlangeW@GlobalVariables", 1.5, 0.1, 50));
            part.Parameters.Add(new CatalogParameter { Key = "Seal", Label = "Seal", Type = ParamType.Enum, Options = new List<string>(Bearings.SealNames), DefaultOption = "ZZ" });
            part.Properties["Description"] = "Ball bearing";
            return part;
        }

        /// <summary>Adds the built-in parts to a catalog (once).</summary>
        public static Catalog AddTo(Catalog catalog)
        {
            if (catalog.Find(BearingId) == null) catalog.Parts.Add(Bearing());
            return catalog;
        }
    }
}
