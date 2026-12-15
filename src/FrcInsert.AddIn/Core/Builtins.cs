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
                Category = "Bearings & Bushings",
                Tags = new List<string> { "bearing", "ball bearing", "flanged", "hex", "608", "6205", "fr8", "gobilda", "custom" },
                Mode = PartMode.Parametric,
                File = "builtin:bearing",
                Builtin = "bearing",
                Connectors = new List<CatalogConnector> { new CatalogConnector { Name = "Face" } },
            };
            // the default matches the default sizes below, so "Insert" from the list gives a named 608ZZ, not "Custom 8x22x7"
            part.Parameters.Add(new CatalogParameter { Key = "Code", Label = "Code", Type = ParamType.String, DefaultOption = "608ZZ" });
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

        public const string ScrewMetricId = "frc-screw-metric", ScrewInchId = "frc-screw-inch";

        /// <summary>
        /// Screw builder: socket / button / flat head, any standard size, any length. One equation-driven master
        /// per unit system; each screw is a configuration named like "M3x10 SHCS".
        /// </summary>
        public static CatalogPart Screw(bool metric)
        {
            var sizes = metric ? Screws.Metric : Screws.Inch;
            var part = new CatalogPart
            {
                Id = metric ? ScrewMetricId : ScrewInchId,
                Name = metric ? "Screws: socket, button, countersunk (metric)" : "Screws: socket, button, countersunk (inch)",
                Vendor = "Built in",
                Category = "Fasteners/Screws & Bolts",
                Tags = new List<string> { "screw", "bolt", "shcs", "bhcs", "fhcs", "socket", "button", "flat", "countersunk", "fastener",
                                          metric ? "metric" : "inch", metric ? "m3" : "10-32", metric ? "m4" : "1/4-20" },
                Mode = PartMode.Parametric,
                File = "builtin:" + (metric ? "screw-metric" : "screw-inch"),
                Builtin = metric ? "screw-metric" : "screw-inch",
                Connectors = new List<CatalogConnector> { new CatalogConnector { Name = "Seat" } },
            };
            var type = new CatalogParameter { Key = "Type", Label = "Head", Type = ParamType.Enum, Options = new List<string>(Screws.Types), DefaultOption = Screws.Types[0] };
            for (var i = 0; i < Screws.Types.Length; i++)
                type.OptionValues[Screws.Types[i]] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Type"] = (i + 1).ToString() };
            part.Parameters.Add(type);
            var size = new CatalogParameter { Key = "Size", Label = "Size", Type = ParamType.Enum, DefaultOption = metric ? "M3" : "#10-32" };
            foreach (var s in sizes)
            {
                size.Options.Add(s.Name);
                size.OptionValues[s.Name] = Screws.Values(s, metric);
            }
            part.Parameters.Add(size);
            part.Parameters.Add(new CatalogParameter
            {
                Key = "Length", Label = "Length", Type = ParamType.Number, Unit = metric ? "mm" : "in", Drives = "L@GlobalVariables",
                Default = metric ? 10 : 0.5, Min = metric ? 2 : 0.125, Max = metric ? 200 : 8, Step = metric ? 1 : 0.125,
            });
            part.Properties["Description"] = "Screw";
            return part;
        }

        public const string ShaftId = "frc-shaft";

        /// <summary>Shaft builder: hex or round stock of any size, cut to any length. Each is a configuration
        /// of one shipped master, named like "1/2 hex x 6 in", with an "End" coordinate system on its axis.</summary>
        public static CatalogPart Shaft()
        {
            var part = new CatalogPart
            {
                Id = ShaftId,
                Name = "Shaft builder (hex / round, any size)",
                Vendor = "Built in",
                Category = "Extrusions & Shafts/Shafts",
                Tags = new List<string> { "shaft", "hex shaft", "round shaft", "axle", "1/2 hex", "3/8 hex", "8mm", "dead axle", "stock" },
                Mode = PartMode.Parametric,
                File = "builtin:shaft",
                Builtin = "shaft",
                Connectors = new List<CatalogConnector> { new CatalogConnector { Name = "End" } },
            };
            var shape = new CatalogParameter { Key = "Shape", Label = "Shape", Type = ParamType.Enum, Options = { Shafts.Hex, Shafts.Round }, DefaultOption = Shafts.Hex };
            shape.OptionValues[Shafts.Hex] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Type"] = "1" };
            shape.OptionValues[Shafts.Round] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Type"] = "2" };
            part.Parameters.Add(shape);
            bool IsHex(IDictionary<string, string> sel) => sel.TryGetValue("Shape", out var v) && VariantResolver.Same(v, Shafts.Hex);
            part.Parameters.Add(new CatalogParameter
            {
                Key = "Size", Label = "Diameter", Type = ParamType.Number, Unit = "mm", Drives = "S@GlobalVariables",
                Default = 12.7, Min = Shafts.MinSize, Max = Shafts.MaxSize,
                Suggest = sel => Shafts.CommonSizes(IsHex(sel)),
                LabelFor = sel => IsHex(sel) ? "Across flats" : "Diameter",
            });
            part.Parameters.Add(new CatalogParameter
            {
                Key = "Length", Label = "Length", Type = ParamType.Number, Unit = "in", Drives = "L@GlobalVariables",
                Default = 6, Min = 0.04, Max = 96, Step = 0.25,
            });
            // what's on each end: nothing, a tapped hole, or a tapped hole with a button-head bolt and washer
            foreach (var (key, label, variable) in new[] { ("End1", "End 1", "End1"), ("End2", "End 2", "End2") })
            {
                var end = new CatalogParameter { Key = key, Label = label, Type = ParamType.Enum, DefaultOption = Shafts.Ends[0] };
                for (var i = 0; i < Shafts.Ends.Length; i++)
                {
                    end.Options.Add(Shafts.Ends[i]);
                    end.OptionValues[Shafts.Ends[i]] = Shafts.EndValues(variable, i);
                }
                part.Parameters.Add(end);
            }
            part.Properties["Description"] = "Shaft";
            return part;
        }

        public const string NutMetricId = "frc-nut-metric", NutInchId = "frc-nut-inch";

        /// <summary>Hex nuts and flat washers for the screw builder's sizes; one master per unit system.</summary>
        public static CatalogPart Nut(bool metric)
        {
            var part = new CatalogPart
            {
                Id = metric ? NutMetricId : NutInchId,
                Name = metric ? "Nut & washer builder (metric)" : "Nut & washer builder (inch)",
                Vendor = "Built in",
                Category = "Fasteners/Nuts & Washers",
                Tags = new List<string> { "nut", "hex nut", "washer", "flat washer", "fastener", metric ? "metric" : "inch",
                                          metric ? "m3" : "10-32", metric ? "m4" : "1/4-20" },
                Mode = PartMode.Parametric,
                File = "builtin:" + (metric ? "nut-metric" : "nut-inch"),
                Builtin = metric ? "nut-metric" : "nut-inch",
                Connectors = new List<CatalogConnector> { new CatalogConnector { Name = "Face" } },
            };
            var type = new CatalogParameter { Key = "Type", Label = "Type", Type = ParamType.Enum, Options = new List<string>(Nuts.Types), DefaultOption = Nuts.Types[0] };
            for (var i = 0; i < Nuts.Types.Length; i++)
                type.OptionValues[Nuts.Types[i]] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Type"] = (i + 1).ToString() };
            part.Parameters.Add(type);
            var size = new CatalogParameter { Key = "Size", Label = "Size", Type = ParamType.Enum, DefaultOption = metric ? "M3" : "#10-32" };
            foreach (var s in metric ? Nuts.Metric : Nuts.Inch)
            {
                size.Options.Add(s.Name);
                size.OptionValues[s.Name] = Nuts.Values(s, metric);
            }
            part.Parameters.Add(size);
            part.Properties["Description"] = "Nut / washer";
            return part;
        }

        /// <summary>Adds the built-in parts to a catalog (once).</summary>
        public static Catalog AddTo(Catalog catalog)
        {
            if (catalog.Find(BearingId) == null) catalog.Parts.Add(Bearing());
            if (catalog.Find(ScrewMetricId) == null) catalog.Parts.Add(Screw(true));
            if (catalog.Find(ScrewInchId) == null) catalog.Parts.Add(Screw(false));
            if (catalog.Find(ShaftId) == null) catalog.Parts.Add(Shaft());
            if (catalog.Find(NutMetricId) == null) catalog.Parts.Add(Nut(true));
            if (catalog.Find(NutInchId) == null) catalog.Parts.Add(Nut(false));
            return catalog;
        }
    }
}
