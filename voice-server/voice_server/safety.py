from __future__ import annotations

import re

from .contracts import AllowedNumber, ConversationTurn, VoiceToolBundle


ARABIC_NUMBER = re.compile(r"(?<![\w])[-+]?\d+(?::\d{1,2}(?:\.\d+)?)?(?:\.\d+)?%?(?![\w])", re.UNICODE)
CHINESE_NUMBER = re.compile(r"[零〇一二兩三四五六七八九十百千萬億点點]+")
ENGLISH_NUMBER = re.compile(
    r"\b(?:zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand)\b",
    re.IGNORECASE,
)


def validate_answer_numbers(answer: str, allowed: list[AllowedNumber]) -> tuple[bool, list[str]]:
    remaining = answer
    forms = sorted({form for number in allowed for form in number.accepted_forms}, key=len, reverse=True)
    for form in forms:
        remaining = re.sub(rf"(?<![\w]){re.escape(form)}(?![\w])", " ", remaining, flags=re.IGNORECASE)
    rejected = ARABIC_NUMBER.findall(remaining) + CHINESE_NUMBER.findall(remaining) + ENGLISH_NUMBER.findall(remaining)
    return not rejected, list(dict.fromkeys(value.lower() for value in rejected))


def validate_decision_consistency(answer: str, bundle: VoiceToolBundle) -> bool:
    if re.search(r"(?:允[许許]|准[许許]|批准|[获獲]准)[^。！？.!?]{0,24}(?:雨胎|[湿濕]地胎)|(?:雨胎|[湿濕]地胎)[^。！？.!?]{0,24}(?:允[许許]|准[许許]|批准)|\b(?:allow\w*|permit\w*|authori[sz]\w*|legal)\b[^.!?]{0,48}\b(?:wet|rain)\s+(?:tyres?|tires?)\b|\b(?:wet|rain)\s+(?:tyres?|tires?)\b[^.!?]{0,48}\b(?:allow\w*|permit\w*|authori[sz]\w*|legal)\b", answer, re.I):
        return False
    if bundle.tool_result.tool_name == "get_top_speed":
        if re.search(r"\bmph\b|英里|[-−]\s*\d", answer, re.I):
            return False
        if bundle.tool_result.fields.get("scope") == "compare":
            direction = bundle.tool_result.fields.get("comparison_direction")
            if direction == "higher" and re.search(r"\blower\b|\bslower\b|更低|低了|較低|较低|更慢|慢了", answer, re.I):
                return False
            if direction == "lower" and re.search(r"\bhigher\b|\bfaster\b|更高|高了|較高|较高|更快|快了", answer, re.I):
                return False
    decision = bundle.tool_result.fields.get("decision")
    if not isinstance(decision, str):
        return True
    text = answer.casefold()
    contains = lambda *phrases: any(phrase in text for phrase in phrases)
    uncertainty = contains("cannot confirm", "can't confirm", "unknown", "not enough", "unavailable",
                           "無法確認", "不能確認", "資料不足", "数据不足", "未知")
    affirmative = contains("yes", "affirmative", "stay out", "can finish", "足夠", "足够", "可以完成", "多留一圈")
    negative = contains("no", "negative", "do not stay out", "cannot finish", "short", "不足", "不要多留", "位置風險", "位置风险")
    pit = contains("pit this lap", "box this lap", "進站", "进站", "入站")
    rules = {
        "unknown": uncertainty,
        "can_finish": affirmative and not negative,
        "stay_out": affirmative and not negative,
        "cannot_finish": negative and not affirmative,
        "pit_for_fuel": negative and not affirmative,
        "position_at_risk": negative and not affirmative,
        "pit_now": pit,
        "already_pitting": contains("already", "pit road", "維修區", "维修区"),
    }
    return rules.get(decision, True)


def select_tool_key(question: str) -> str | None:
    q = question.casefold()
    contains = lambda *words: any(word in q for word in words)
    if re.search(r"\b(?:top|max(?:imum)?|peak)\s*(?:straight.line\s*)?speed\b|最高(?:尾速|時速|时速|速度|車速|车速|跑|開|开)|極速|极速|尾速", q):
        return "top_speed"
    if contains("stay out", "one more lap", "多跑一圈", "多留一圈", "再跑一圈", "再留一圈"):
        return "can_stay_out"
    if contains("defend", "cover", "protect", "防守", "守住", "守位", "守一下"):
        return "relative_pace_behind"
    if contains("should i pit", "should we pit", "is it worth pitting", "pit now", "現在進站", "现在进站"):
        return "should_pit"
    if contains("can we finish", "can i finish", "fuel to the end", "能否完賽", "能否完赛", "可以跑完"):
        return "can_finish"
    relative = contains("catching", "closing", "gaining", "faster", "quicker", "追近", "逼近", "比我快")
    asks_where = contains("corner", "turn", "where", "彎", "弯", "哪")
    if relative and not asks_where and contains("behind", "後車", "后车", "後面", "后面"):
        return "relative_pace_behind"
    if relative and not asks_where and contains("ahead", "front", "前車", "前车", "前面"):
        return "relative_pace_ahead"
    if contains("front car", "car in front", "front gap"):
        return "car_ahead"
    if contains("who are you", "what are you", "what can you do", "your capabilities", "你是誰", "你是谁", "你能做", "可以做甚麼", "可以做什么"):
        return "identity"
    if contains("fuel", "油", "續航"):
        return "fuel"
    if (contains("headwind", "tailwind", "crosswind", "風向", "风向", "逆風", "逆风", "順風", "顺风", "側風", "侧风")
            or re.search(r"\bwind\b", q)):
        return "wind"
    corner_comparison = (contains("哪些彎", "哪些弯", "哪幾個彎", "哪几个弯", "那幾個彎", "那几个弯",
                                  "哪個彎", "哪个弯", "那個彎", "那个弯", "which corner", "what corner",
                                  "which turn", "what turn", "where is", "where am i") and
                         contains("快", "慢", "faster", "slower", "gain", "gaining", "lose", "losing"))
    if corner_comparison:
        return "corners_behind" if contains("後車", "后车", "behind", "rear car") else "corners_ahead"
    if contains("ahead", "前車", "前面"):
        return "car_ahead"
    if contains("behind", "後車", "後面", "威脅"):
        return "car_behind"
    if contains("position", "名次", "位置"):
        return "position"
    if contains("box now", "this lap", "今圈", "現在入站"):
        return "box_now"
    if contains("pit", "box", "入站", "進站"):
        return "pit_window"
    asks_tyre = contains("tyre", "tire", "compound", "slick", "輪胎", "轮胎", "雨胎", "乾胎", "干胎")
    if asks_tyre and contains("pace", "lap time", "faster", "slower", "compare", "圈速", "快多少", "慢多少"):
        return "tyre_pace"
    if asks_tyre:
        return "tyres"
    if contains("weather", "rain", "wet", "天氣", "雨", "濕", "賽道狀態"):
        return "weather"
    if contains("repair", "damage", "維修", "損壞"):
        return "repairs"
    if contains("pace", "lap time", "圈速", "目標"):
        if contains("push", "攻", "推"):
            return "pace_push"
        if contains("save", "省", "慳"):
            return "pace_save"
        return "pace_race"
    return None


def select_follow_up_tool_key(question: str, context: list[ConversationTurn]) -> str | None:
    if not context:
        return None
    q = question.casefold().strip()
    phrases = (
        "what should i do", "what do i do", "what now", "and now", "how about now", "what about that",
        "is he faster", "is he quicker", "is he catching", "is he closing", "what about him",
        "should i do", "then what", "is that okay", "現在怎麼辦", "现在怎么办", "我現在該怎麼辦",
        "我现在该怎么办", "那怎麼辦", "那怎么办", "而家點", "咁點", "點算", "怎麼辦", "怎么办",
        "然後呢", "然后呢", "現在呢", "现在呢",
    )
    if not any(phrase in q for phrase in phrases):
        return None
    if any(word in q for word in ("faster", "quicker", "catching", "closing", "快", "追近", "逼近")):
        if context[-1].target_reference == "car_ahead":
            return "relative_pace_ahead"
        if context[-1].target_reference == "car_behind":
            return "relative_pace_behind"
    key = context[-1].suggested_tool_key
    if context[-1].topic == "pit" and any(word in q for word in ("now", "現在", "而家")):
        return "box_now"
    return key


def select_top_speed_bundle(bundle: VoiceToolBundle, question: str) -> VoiceToolBundle:
    if bundle.tool_result.tool_name != "get_top_speed":
        return bundle
    def has(pattern: str) -> bool:
        return bool(re.search(pattern, question, re.I))
    scope = ("compare" if has(r"比|對比|对比|比較|比较|差|compare|versus|\bvs\b|difference|higher|lower|faster|slower")
             else "previous" if has(r"上一圈|上圈|前一圈|last\s+lap|previous\s+lap")
             else "current" if has(r"本圈|這圈|这圈|這一圈|这一圈|this\s+lap|current\s+lap") else "session")
    if has(r"前車|前车|後車|后车|對手|对手|car ahead|car behind|opponent|leader|\bp\s*\d|第一名|車號|车号"):
        scope = "opponent_unavailable"
    elif has(r"直道|直線|直线|\bstraight\b"):
        scope = "location_unavailable"
    keys = {"current": {"current_top_speed_kph"}, "previous": {"previous_top_speed_kph"},
            "session": {"session_top_speed_kph"}, "compare": {"current_top_speed_kph", "previous_top_speed_kph", "comparison_difference_kph"}}.get(scope, set())
    fields = dict(bundle.tool_result.fields, scope=scope)
    for key in ("current_top_speed_kph", "previous_top_speed_kph", "session_top_speed_kph", "comparison_difference_kph"):
        if key not in keys:
            fields[key] = None
    return bundle.model_copy(update={"tool_result": bundle.tool_result.model_copy(update={"fields": fields}),
        "allowed_numbers": [number for number in bundle.allowed_numbers if number.id in keys]})


def safe_fallback(bundle: VoiceToolBundle | None, language: str) -> str:
    english = language.lower().startswith("en")
    if bundle is None:
        return "Data unclear. Please repeat." if english else "資料不清楚，請再問一次。"
    fields = bundle.tool_result.fields
    display = {number.id: number.display for number in bundle.allowed_numbers}
    name = bundle.tool_result.tool_name
    if name == "get_top_speed":
        scope = fields.get("scope", "session")
        if scope == "opponent_unavailable":
            return "Opponent top-speed data isn't available." if english else "目前沒有對手的最高尾速資料。"
        if scope == "location_unavailable":
            return "Top speeds aren't recorded by straight yet." if english else "目前還沒有按直道區分的最高尾速紀錄。"
        if scope == "compare":
            delta = display.get("comparison_difference_kph")
            if delta is None:
                return "Both laps' observed top speeds are not available yet." if english else "目前還沒有這兩圈的最高尾速可供比較。"
            direction = fields.get("comparison_direction")
            observed = " observed peak" if not fields.get("previous_lap_complete") else ""
            return (f"This lap's observed peak is {delta} km/h {'higher' if direction == 'higher' else 'lower' if direction == 'lower' else 'different'} than last lap's{observed}. This lap is unfinished." if english
                    else f"這圈目前最高尾速比上一圈已記錄峰值{'高' if direction == 'higher' else '低' if direction == 'lower' else '相差'} {delta} 公里／小時，這圈尚未完成。")
        value = display.get({"current": "current_top_speed_kph", "previous": "previous_top_speed_kph"}.get(scope, "session_top_speed_kph"))
        if value is None:
            return "No reliable top-speed record is available for that period yet." if english else "目前還沒有這段時間的可靠最高尾速紀錄。"
        prefix = {"current": "This lap so far", "previous": "Last lap's observed peak"}.get(scope, "Since recording started, our top speed")
        chinese = {"current": "這圈目前最高尾速", "previous": "上一圈已記錄的最高尾速"}.get(scope, "從開始記錄到現在，最高尾速")
        return f"{prefix}: {value} km/h." if english else f"{chinese} {value} 公里／小時。"
    low = bundle.tool_result.confidence < 0.45
    suffix = " Confidence is low." if english and low else "，目前可信度較低。" if low else ""
    if name == "get_car_ahead" and fields.get("gap_seconds") is not None:
        return (f"Car ahead, gap {display.get('gap_seconds')} seconds.{suffix}" if english
                else f"前車距離 {display.get('gap_seconds')} 秒{suffix or '。'}")
    if name == "get_car_behind" and fields.get("gap_seconds") is not None:
        return (f"Car behind, gap {display.get('gap_seconds')} seconds.{suffix}" if english
                else f"後車距離 {display.get('gap_seconds')} 秒{suffix or '。'}")
    if name in ("get_relative_pace_ahead", "get_relative_pace_behind"):
        gain = display.get("opponent_gain_seconds_per_lap")
        subject = "Car ahead" if name.endswith("ahead") else "Car behind"
        subject_zh = "前車" if name.endswith("ahead") else "後車"
        if gain is not None and fields.get("opponent_gain_seconds_per_lap", 0) > 0:
            return (f"{subject} is about {gain} seconds per lap faster.{suffix}" if english
                    else f"{subject_zh}近期每圈約快 {gain} 秒{suffix or '。'}")
        return ("Not enough recent clean laps to judge relative pace." if english
                else "近期有效圈樣本不足，暫時無法判斷相對速度。")
    if name == "decide_can_finish":
        decision = fields.get("decision")
        if decision == "can_finish":
            margin = display.get("fuel_margin_liters")
            return (f"Yes, fuel is sufficient. Margin {margin} liters." if english
                    else f"可以完成賽程，預計剩餘 {margin} 公升燃油。")
        if decision == "cannot_finish":
            deficit = display.get("fuel_deficit_liters")
            return (f"No, fuel is short by {deficit} liters." if english
                    else f"燃油不足，預計短缺 {deficit} 公升。")
        return "Cannot confirm the finish yet." if english else "目前無法確認能否完成賽程。"
    if name == "decide_can_stay_out":
        decision = fields.get("decision")
        if decision == "stay_out":
            return "Yes, stay out one more lap." if english else "可以多留一圈。"
        if decision == "pit_for_fuel":
            return "Do not stay out; fuel is insufficient." if english else "不要多留一圈，燃油不足。"
        if decision == "position_at_risk":
            return "Staying out puts the position at risk." if english else "多留一圈會有位置風險。"
        return "Cannot confirm another lap yet." if english else "目前無法確認是否適合多留一圈。"
    if name == "decide_should_pit":
        if fields.get("decision") == "pit_now":
            return "Pit this lap. Fuel is critical." if english else "今圈進站，燃油已到臨界範圍。"
        if fields.get("decision") == "already_pitting":
            return "Complete the current stop." if english else "繼續完成目前停站。"
        return ("Cannot recommend pitting; pit loss and rejoin traffic are unavailable." if english
                else "缺少維修區損失和出站交通資料，不能確認現在是否應進站。")
    if name == "get_pace_target" and fields.get("target_lap_seconds") is not None:
        return (f"Target lap {display.get('target_lap_seconds')} seconds.{suffix}" if english
                else f"目標圈速 {display.get('target_lap_seconds')} 秒{suffix or '。'}")
    if name == "get_fuel_status" and fields.get("fuel_liters") is not None:
        return (f"Fuel {display.get('fuel_liters')} liters.{suffix}" if english
                else f"現有燃油 {display.get('fuel_liters')} 公升{suffix or '。'}")
    if name == "get_pit_window" and fields.get("box_now") is True:
        return "Box this lap." if english else "今圈進站。"
    if name == "get_weather":
        wet = fields.get("is_wet")
        raining = fields.get("is_raining_on_track")
        if raining is True and wet is False:
            light = fields.get("rain_intensity") == "light"
            return (("Light rain on track, but the surface is still mostly dry." if light
                     else "It is raining on track, but the surface is still mostly dry.") if english
                    else ("賽道正在下小雨，但路面目前仍偏乾。" if light
                          else "賽道正在下雨，但路面目前仍偏乾。"))
        if raining is False and wet is True:
            return ("It is not raining on track, but the surface remains wet." if english
                    else "賽道目前沒有降雨，但路面仍然濕滑。")
        if raining is True and wet is True:
            return ("It is raining on track and the surface is wet." if english
                    else "賽道正在下雨，路面已經濕滑。")
        if wet is True:
            return "Track is wet. Reduce risk." if english else "賽道濕滑，降低風險。"
        if wet is False:
            return "Track is dry." if english else "目前賽道乾燥。"
    if name == "get_relative_wind":
        direction = fields.get("relative_wind")
        strength = fields.get("wind_strength")
        if direction == "calm":
            return "Wind is weak with no significant effect." if english else "目前風勢很弱，沒有明顯影響。"
        messages = {
            "headwind": ("Headwind currently. Expect lower straight-line speed.", "目前是逆風，直路尾速可能降低。"),
            "tailwind": ("Tailwind currently. Leave more braking margin.", "目前是順風，制動區預留更多餘量。"),
            "crosswind_from_left": ("Crosswind from the left. Watch for drift to the right.", "目前有左側來風，留意車輛向右偏移。"),
            "crosswind_from_right": ("Crosswind from the right. Watch for drift to the left.", "目前有右側來風，留意車輛向左偏移。"),
        }
        if direction in messages:
            message = messages[direction][0 if english else 1]
            return ("Strong " + message[0].lower() + message[1:]) if english and strength == "strong" else message
    if name in ("compare_corners_ahead", "compare_corners_behind"):
        ahead = name.endswith("ahead")
        status = fields.get("status")
        if status == "track_landmarks_unavailable":
            return "No corner landmark data is available for this layout." if english else "目前賽道沒有可用的彎道資料。"
        if status == "collecting":
            return "Collecting complete corner segments for both cars." if english else "正在收集你和對手的完整彎道分段。"
        if status == "opponent_unavailable":
            return (("No reliable same-class car ahead is available." if ahead else "No reliable same-class car behind is available.") if english
                    else ("目前沒有可靠的同組別前車。" if ahead else "目前沒有可靠的同組別後車。"))
        if status == "no_faster_landmark":
            return (("The car ahead is not clearly faster through any sampled corner." if ahead else "The car behind is not clearly faster through any sampled corner.") if english
                    else ("前車目前沒有任何彎道明顯比你快。" if ahead else "後車目前沒有任何彎道明顯比你快。"))
        parts = []
        for index in range(1, 4):
            corner = fields.get(f"faster_corner_{index}_name")
            delta = display.get(f"faster_corner_{index}_delta_seconds")
            if corner and delta:
                parts.append(f"{corner}, {delta} seconds faster" if english else f"{corner} 快 {delta} 秒")
        if parts:
            subject = "The car ahead" if ahead else "The car behind"
            return f"{subject} is faster at {'; '.join(parts)}." if english else f"{'前車' if ahead else '後車'}在{'，'.join(parts)}。"
    if name == "get_tyre_recommendation":
        recommendation = fields.get("recommended_tyre_type")
        if recommendation == "wet":
            return ("Wet tyres are recommended. Confirm the available compound." if english
                    else "建議使用濕地輪胎，入站前確認可用胎種。")
        if recommendation == "dry":
            return ("Dry tyres are recommended. Confirm the available compound." if english
                    else "建議使用乾地輪胎，入站前確認可用胎種。")
    if name == "compare_tyre_pace":
        faster = display.get("comparison_faster_by_seconds_per_lap")
        slower = display.get("comparison_pace_delta_seconds_per_lap")
        tyre = fields.get("comparison_tyre_type")
        if faster is not None:
            return (f"Same-class cars on {tyre} tyres are about {faster} seconds faster per lap.{suffix}" if english
                    else f"同組別使用 {tyre} 胎的車輛，每圈約快 {faster} 秒{suffix or '。'}")
        if slower is not None and fields.get("comparison_is_faster") is False:
            return (f"Same-class cars on {tyre} tyres are about {slower} seconds slower per lap.{suffix}" if english
                    else f"同組別使用 {tyre} 胎的車輛，每圈約慢 {slower} 秒{suffix or '。'}")
    if name == "get_repairs" and fields.get("repair_recommended") is False:
        return "No required repairs." if english else "目前沒有必要維修。"
    if name == "get_engineer_identity":
        return ("I'm your AI race engineer. I can help with fuel, pace, traffic, positions, pit windows, weather, wind, corner comparisons, tyres, and repairs."
                if english else "我是你的 AI 賽道工程師，可以協助燃油、圈速、交通、位置、入站窗口、天氣、風向、彎道比較、輪胎和維修。")
    return "Data unclear. Please repeat." if english else "資料不清楚，請再問一次。"
