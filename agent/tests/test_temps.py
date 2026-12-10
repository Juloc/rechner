"""Temperaturen echter CPU- und Board-Sensoren (docs/SHELL-UMBAU.md Punkt 15): nur auf echter Hardware, nur bekannte Treiber, Werte geprueft."""
import os
import tempfile
import unittest

from test_host import agent


def tree(files):
    root = tempfile.mkdtemp(prefix="julos-temps-")
    for rel, text in files.items():
        p = os.path.join(root, rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "w") as f:
            f.write(text)
    return root


class TempTests(unittest.TestCase):
    def test_a_real_cpu_sensor_is_reported_hottest_first(self):
        root = tree({
            "class/hwmon/hwmon0/name": "coretemp\n", "class/hwmon/hwmon0/temp1_input": "54000\n", "class/hwmon/hwmon0/temp1_label": "Package id 0\n",
            "class/hwmon/hwmon0/temp2_input": "61500\n", "class/hwmon/hwmon0/temp2_label": "Core 0\n",
            "class/hwmon/hwmon1/name": "nvme\n", "class/hwmon/hwmon1/temp1_input": "40000\n",          # Platte: steht schon bei SMART
            "class/hwmon/hwmon2/name": "acpitz\n", "class/hwmon/hwmon2/temp1_input": "27800\n",        # ACPI: oft ein fester Wert
        })
        self.assertEqual(agent.read_temps(root), [{"label": "coretemp Core 0", "c": 62}, {"label": "coretemp Package id 0", "c": 54}])

    def test_a_vm_or_container_reports_nothing(self):
        root = tree({"class/hwmon/hwmon0/name": "coretemp", "class/hwmon/hwmon0/temp1_input": "50000"})
        self.assertEqual(agent.read_temps(root, "vm"), [])
        self.assertEqual(agent.read_temps(root, "container"), [])

    def test_thermal_zones_of_the_cpu_without_hwmon_and_implausible_values_dropped(self):
        root = tree({"class/thermal/thermal_zone0/type": "cpu-thermal\n", "class/thermal/thermal_zone0/temp": "47236\n",
                     "class/thermal/thermal_zone1/type": "acpitz\n", "class/thermal/thermal_zone1/temp": "16800\n"})
        self.assertEqual(agent.read_temps(root), [{"label": "cpu-thermal", "c": 47}])
        bad = tree({"class/hwmon/hwmon0/name": "k10temp", "class/hwmon/hwmon0/temp1_input": "0", "class/hwmon/hwmon0/temp2_input": "200000", "class/hwmon/hwmon0/temp3_input": "x"})
        self.assertEqual(agent.read_temps(bad), [])
        self.assertEqual(agent.read_temps("/nonexistent-julos"), [])


if __name__ == "__main__":
    unittest.main()


class WorkareaTests(unittest.TestCase):
    """Arbeitsbereich ohne Panels (docs/SHELL-UMBAU.md Punkt 18): nur gelesen, in Pixeln relativ zum Bildschirm."""
    class Rect:
        def __init__(self, x, y, w, h):
            self.x, self.y, self.width, self.height = x, y, w, h

    class Mon:
        def __init__(self, geo, wa, k=1):
            self.geo, self.wa, self.k = geo, wa, k
        def get_geometry(self): return self.geo
        def get_workarea(self): return self.wa
        def get_scale_factor(self): return self.k

    def test_a_bottom_panel_leaves_the_area_above_it(self):
        R, M = self.Rect, self.Mon
        self.assertEqual(agent.workarea_of(M(R(0, 0, 1280, 800), R(0, 0, 1280, 768))), {"x": 0, "y": 0, "w": 1280, "h": 768, "mw": 1280, "mh": 800})

    def test_scale_and_monitor_offset_are_applied(self):
        R, M = self.Rect, self.Mon
        self.assertEqual(agent.workarea_of(M(R(100, 0, 640, 400), R(100, 14, 640, 386), k=2)), {"x": 0, "y": 28, "w": 1280, "h": 772, "mw": 1280, "mh": 800})

    def test_nothing_to_read(self):
        class Broken:
            def get_scale_factor(self): raise RuntimeError("weg")
        self.assertIsNone(agent.workarea_of(None))
        self.assertIsNone(agent.workarea_of(Broken()))
