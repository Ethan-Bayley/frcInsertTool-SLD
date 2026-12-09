using System;
using System.Collections.Generic;
using System.Linq;

namespace FrcInsert.Core
{
    /// <summary>
    /// The parts almost every robot uses, shown at the top of the home page. Ids that aren't in the loaded library
    /// are skipped, so a small library still works.
    /// </summary>
    public static class QuickAccess
    {
        public static readonly string[] Frc =
        {
            // structure and fasteners
            "sample-tube", "frc-shaft", "frc-screw-inch", "frc-nut-inch", "sample-spacer", "frc-bearing",
            "wcp-gussets", "am-1-2-in-pitch-gussets", "wcp-tube-plugs", "wcp-clamping-shaft-collars", "wcp-ball-bearings",
            "wcp-bearing-mounts-retention-plates",
            // motors and controllers
            "wcp-kraken-motors", "rev-21-1650", "rev-21-1652", "rev-21-1651", "ctre-falcon-500-powered-by-talon-fx",
            "rev-11-2158", "rev-11-2159",
            // power transmission
            "wcp-htd-timing-pulleys", "wcp-25-sprockets", "wcp-steel-hex-bore-gears", "wcp-aluminum-hex-bore-gears",
            "am-toughbox-mini-s", "rev-21-2101",
            // drivetrain
            "rev-21-3005", "wcp-swerve-x2i", "wcp-swerve-x2", "wcp-colson-wheels", "am-compliant-wheels",
            // electronics
            "rev-11-1850", "ctre-cancoder", "ctre-pigeon-2", "rev-11-3174", "wcp-limelight-vision-camera",
        };

        public static readonly string[] Ftc =
        {
            "gb-1120-series-u-channel", "gb-1121-series-low-side-u-channel", "frc-screw-metric", "frc-nut-metric",
            "frc-shaft", "frc-bearing", "gb-1611-series-flanged-ball-bearing",
            "gb-5203-series-yellow-jacket-planetary-gear-motor", "gb-2000-series-dual-mode-servo",
            "gb-3606-series-mecanum-wheel", "gb-1310-series-hyper-hub", "gb-1309-series-sonic-hub",
            "gb-4-stage-viper-slide-kit", "gb-3110-0002-0002", "rev-31-1595", "rev-31-1153", "gb-3122-0002-0001",
        };

        /// <summary>The Quick Access parts for a program that are in this catalog, in list order.</summary>
        public static List<CatalogPart> For(Catalog catalog, string program)
        {
            var ids = string.Equals(program, "FTC", StringComparison.OrdinalIgnoreCase) ? Ftc : Frc;
            return ids.Select(catalog.Find).Where(p => p != null && p.IsFor(program)).ToList();
        }
    }
}
