from aci_worker.utils import classify_line_kind, looks_like_equation


def test_equation_rule_rejects_definition_fragment():
    assert looks_like_equation("= area of shear reinforcement within spacing s, mm2") is False


def test_equation_rule_accepts_assignment():
    assert looks_like_equation("Vn = Vc + Vs") is True


def test_line_classification_rules():
    assert classify_line_kind("18.7.5 Special Structural Wall Requirements") == "heading"
    assert classify_line_kind("shear strength: nominal shear capacity of section") == "definition"
    assert classify_line_kind("Vn = Vc + Vs") == "equation"
    assert classify_line_kind("Figure 4. Design shear envelope") == "figure-caption"
    assert classify_line_kind("| Parameter | Value |") == "table-row"
