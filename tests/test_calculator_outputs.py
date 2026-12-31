"""A game update must not leave removed types in the compiler's source glob."""
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "source"))
from prepare_calculator import prepare


class CalculatorOutputs(unittest.TestCase):
    def test_removed_type_leaves_lowered_compiler_inputs(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source, output = root / "native", root / "lowered"
            source.mkdir()
            (source / "Retained.cs").write_text("class Retained {}\n")
            removed = source / "Removed.cs"
            removed.write_text("class Removed {}\n")
            prepare(source, output)
            notes = output / "notes.json"
            notes.write_text('{"keep": true}\n')

            removed.unlink()
            receipt = prepare(source, output)

            self.assertEqual({p.name for p in output.glob("*.cs")}, {"Retained.cs"})
            self.assertEqual(set(receipt), {"Retained.cs"})
            self.assertEqual((output / "Retained.cs").read_text(), "class Retained {}\n")
            self.assertEqual(notes.read_text(), '{"keep": true}\n')


if __name__ == "__main__":
    unittest.main()
