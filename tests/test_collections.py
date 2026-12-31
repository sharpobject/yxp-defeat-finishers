"""Input-independent tests for the detached calculator preparation."""
import unittest

from source.prepare_collections import transform


class CollectionPreparation(unittest.TestCase):
    def test_carefree_uses_input_classifier(self):
        for receiver in ("src", "BattleCardClassification"):
            with self.subTest(receiver=receiver):
                snippet = ("battleDeckIdList.ForEach(delegate (int card) { if ("
                           + receiver + ".IsPuTongGongJi(card)) { attackCount++; } });")
                result = transform("Card_339.cs", snippet)
                self.assertIn(receiver + ".IsPuTongGongJi(battleDeckIdList[cardIndex])", result)
                self.assertNotIn("ForEach", result)
                with self.assertRaises(ValueError):
                    transform("Card_339.cs", snippet.replace("attackCount++;", "attackCount += 2;"))

    def test_context_classification_preserves_effect_code(self):
        snippet = (
            "        protected CardFXConfig m_CardFXConfig;\n"
            "private set\n{ oldVisual(); }\n"
            "void ExecuteEffect(CardExecutionContext input) {\n"
            "if (!BattleCharacter.IsAnimationFXEmpty(m_CardFXConfig.animFX)) { oldEffect(); }\n"
            "BattleCardClassification.Classify(input);\n}"
        )
        result = transform("CardActionBase.cs", snippet)
        self.assertIn("BattleCardClassification.Classify(input);", result)
        self.assertNotIn("m_CardFXConfig", result)
        for changed in ("using System.Linq;\n" + snippet, snippet.replace("Classify", "Any"),
                        snippet.replace("BattleCardClassification", "SomethingElse")):
            with self.assertRaises(ValueError):
                transform("CardActionBase.cs", changed)


if __name__ == "__main__":
    unittest.main()
