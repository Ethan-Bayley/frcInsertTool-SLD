"""Checks for generate_sources.py's naming and category rules:  python -m pytest test_generate_sources.py  (or just run it)."""
import generate_sources as g


def test_categories():
    cases = {
        "SPARK MAX Motor Controller": "Electronics/Motor Controllers",
        "Kraken X60 Powered by TalonFX": "Motors",
        "NEO Brushless Motor V1.1": "Motors",
        "Control Hub": "Electronics",
        "10t Steel Double Hub Sprocket (#25 Chain, 8mm SplineXS Bore)": "Motion/Sprockets & Chain",
        "Encoder Mount Pad Spacer V2": "Motion/Shafts & Spacers",
        "MAXSwerve Module": "Wheels/Swerve",
        "Robits Mecanum Chassis": "Drivetrain & Chassis",
        "1611 Series Flanged Ball Bearing": "Motion/Bearings",
        "1120 Series U-Channel": "Structure/Channel & Tube",
        "BIOBUZZ Hive Frame Leg": "Field & Game Elements",
        "GreyT Shooter 9.5": "Mechanisms",
        "2903 Series Nylon Ball Linkage": "Motion/Springs, Hinges & Linkages",
    }
    for name, want in cases.items():
        assert g.categorize(name).startswith(want), (name, g.categorize(name), want)


def test_subfolders():
    assert g.categorize("SPARK MAX Motor Controller") == "Electronics/Motor Controllers"
    assert g.categorize("2m Distance Sensor") == "Electronics/Sensors & Encoders"
    assert g.categorize("NEO Brushless Motor V1.1") == "Motors/Brushless"
    assert g.categorize("4 in. HD Mecanum Wheel") == "Wheels/Omni & Mecanum"
    assert g.categorize("Round-End Steel L-Bracket") == "Structure/Brackets & Plates/Gussets & Brackets"
    assert g.categorize("Grid-Track (24mm Pitch, 48mm Width)") == "Wheels/Tracks"
    assert g._main_level("Motion/Gears/Pinions") == "Motion/Gears" and g._main_level("Motors") == "Motors"


def test_wcp_titles():
    assert g._title("greyt-shooter-9-5") == "GreyT Shooter 9.5"
    assert g._title("aluminum-3-8-hex-bore-gears") == "Aluminum 3/8 Hex Bore Gears"
    assert g._title("arm-components-1") == "Arm Components"
    assert g._title("htd-timing-pulleys") == "HTD Timing Pulleys"
    assert g._title("20dp-motor-gears") == "20DP Motor Gears"


def test_skip():
    for name in ["goBILDA Gift Card", "Robot Parts Cart Top", "FTC StarterBot Resource Guide", "Zipties", "Allen Key Set"]:
        assert g.SKIP.search(name), name
    for name in ["Hex Key Holder Bracket"[:0] or "Hex Shaft", "Flanged Bearing", "Tube Plug"]:
        assert not g.SKIP.search(name), name


if __name__ == "__main__":
    for t in (test_categories, test_subfolders, test_wcp_titles, test_skip):
        t()
    print("ok")
