"""Decode Lumina's English crafting tooltips into action_effects.tsv fields."""
import re

# Only choose known player job / level conditions. Resolve innermost branches first.
_CONDITION = re.compile(r"<if\(\[gnum(68==|69>=)(\d+)\],([^,<>]*),([^,<>]*)\)>")
_WORDS = "zero one two three four five six seven eight nine ten".split()
_COUNT = r"(\d+|" + "|".join(_WORDS) + ")"


def plain(text, level):
    text = re.sub(r"<(?:edge)?colortype\(\d+\)>", "", text).replace("<br>", "\n")
    marks = set()
    while match := _CONDITION.search(text):
        condition, value, yes, no = match.groups()
        if condition == "68==":
            active = int(value) == 8  # CRP is the representative job for all eight crafters.
        else:
            marks.add(int(value))
            active = level >= int(value)
        text = text[:match.start()] + (yes if active else no) + text[match.end():]
    if "<" in text or ">" in text:
        raise ValueError(f"无法解析英文技能说明中的条件或标记：{text[:240]}")
    return re.sub(r"\s*[\r\n]+\s*", " / ", text).strip(), marks


def effect(name, text):
    def number(pattern):
        match = re.search(pattern, text, re.I)
        if not match:
            return ""
        value = match[1].lower()
        return str(_WORDS.index(value)) if value in _WORDS else value

    progress = number(r"Synthesis Action Efficiency: (\d+)%")
    quality = number(r"Touch Action Efficiency: (\d+)%")
    if both := number(r"(?:^| / )Efficiency: (\d+)%"):
        if "Increases progress" in text or "Increases both progress and quality" in text:
            progress = both
        if "Increases quality" in text or "Increases both progress and quality" in text:
            quality = both
    efficiencies = 1 if both and (progress or quality) else int(bool(progress)) + int(bool(quality))
    if text.count("Efficiency:") != efficiencies:
        raise ValueError(f"{name} 的效率或作用对象无法识别：{text}")
    # English omits the usual 10 durability and Trained Eye's guaranteed success.
    success = number(r"Success Rate: (\d+)%")
    wear = number(r"Durability Cost: (\d+)")
    if not wear and (progress or quality):
        if "greater cost to durability" in text or "Durability Cost:" in text:
            raise ValueError(f"{name} 的耐久消耗无法识别：{text}")
        wear = "0" if "no cost to durability" in text else "5" if "half the durability cost" in text else "10"
    if "Increases quality by 100%." in text:
        quality, success = "max", success or "100"
    percent = number(r"(?:efficiency of [^/]+?|loss of durability) by (\d+)%")
    if "Reduces durability loss of next action to 0" in text:
        wear, percent = "0", "100"
    restore = ("max" if "Restores all item durability" in text else
               number(r"Restores item durability by (\d+)") or number(r"Restores (\d+) points of durability"))
    turns = number(r"(?<!nothing )for (?:the next )?" + _COUNT + r" (?:step|turn)s?\b")

    uses = "1" if "once per synthesis" in text else number(r"up to " + _COUNT + r" times per synthesis")
    quiet = r": Increases Inner Quiet stack by " + _COUNT
    return [progress, quality, wear, success, turns, number(r"Duration: (\d+)s"), percent,
            number(r"Combo Bonus: CP cost reduced to (\d+)"), uses, restore, number(r"Restores (\d+) CP"),
            number("Additional Effect" + quiet), number("Combo Bonus" + quiet),
            number(r"plus (\d+)% for each count of your Inner Quiet stack"), number(r"maximum of (\d+)%"),
            "does not increase step count" in text]
