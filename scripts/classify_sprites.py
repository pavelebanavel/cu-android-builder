#!/usr/bin/env python3
"""Sort the extracted game sprites into a browsable two-style library.

    scripts/classify_sprites.py [sprites-dir]

Input:  work/sprites/manifest.jsonl + work/sprites/original/*.png
Output: work/sprites/library/{pixel,drawn}/<category>/*.png
        work/sprites/library.jsonl
        work/sprites/library/README.md

The split is deliberately conservative. Names, sizes and the source asset file carry
most of the decision; the handful of groups that cannot be told apart by metadata
(painted backdrops, sketch death cards, first-person hands) are listed explicitly.
"""
import json
import os
import re
import shutil
import sys
from collections import Counter, defaultdict

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SPRITES = os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 else os.path.join(ROOT, "work", "sprites")

# ---------------------------------------------------------------------------
# Explicit groups
# ---------------------------------------------------------------------------

# 54x114 monochrome ending / death cards. They are sketch-like drawings, not pixel art.
DEATH_CARDS = {
    "alone", "bloodbag", "brokenleg", "drown", "dune", "experiment", "glowplant",
    "laststand", "lightbulb", "milky", "pistol", "pool", "puppet", "radiation",
    "sandvine", "scientist", "spider", "thornback", "underweight", "wallbiter",
    "wasteland", "waterbottle", "wings", "x", "xaloris",
}

# Painted backdrops and cutscene scenes (large, soft shading).
PAINTED_LOCATIONS = {
    "back1", "back5", "back6", "back7", "back8", "back9", "back10", "back11",
    "back12", "back16", "back18", "earth", "earthend", "genbacknew",
    "genover", "lab", "laststand1", "laststand2", "laststand3", "merccombined",
    "newdeath", "newdeathdrowning", "newdeathviolent", "surface", "surfacemerc",
    "worldgen2", "worldgen3", "worldgen4", "worldgen5", "worldgen6", "worldgen7",
    "worldgen8", "worldgen9", "worldgen10", "worldgen11", "worldgen12",
    "cargoembedded", "bloodpod", "christmastree", "christmaslights", "halloweenmenu",
}

# Painted character art (large soft-shaded creatures).
PAINTED_PLAYERS = {"Finblep"}

# First-person hands: large flat illustrations over the pixel world.
DRAWN_HANDS = re.compile(r"^(handGrasp|handPoint|handLockpick|handTweezers|handSharp|"
                         r"handWrench|handAmputated|handSelfHarm|selfharmdrag)")

# UI / menu paintings, logos, and full-screen overlays.
DRAWN_UI = {"splashscreen", "logonew", "logonewright", "orologo", "creditsback"}
DRAWN_OVERLAYS = {
    "back17", "back17dune", "back17milky", "duneOverlay", "experimentOverlay",
    "milkyOverlay", "sleepingBagOverlay", "dropCapsuleOverlay", "tutorialRadioBeep",
    "tutorialRadioOverlay", "mp3Overlay", "thirdlawdoodle",
}

# Small explicit corrections where the name-based rules guess wrong.
FORCE_HUD = {
    "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "brightness",
    "crouchGuide", "gunejectmagazine", "gunmenubackground", "gunrack", "gunsafety",
    "gununrack", "gununsafety", "traderBuy", "traderMove", "presetdesolate",
    "presetendless", "presetnormal", "presetparadise", "presetrelaxed",
    "presetunchipped", "medal", "computerBack", "containerBack", "arrowDown",
    "modewound", "minigameeye", "minigameeyegone", "charselectpodium", "questionorb",
    "aedpad1", "aedpad2", "normalCircleAlpha", "scannerline", "scannerscan",
    "soundcannonwarning", "defibBackground", "defibrack",
}
FORCE_STATUS = {"hollow", "cargo"}
FORCE_ITEMS = {
    "charcoal", "woundglue", "bloodbag", "bloodbagfill", "bloodcoagulant",
    "bloodCrystal", "bloodCrystalShard", "spentfuel", "syringefill", "goip",
    "tutorialcamera", "tutorialradio", "tutorialspeaker", "handCrankCrank",
    "fleshrebuilderhose", "steelprosthesis", "steelprosthesisoverlay",
    "bucketofchicken", "bucketofnochicken", "frigiantfruit", "frigiantfruitbitten",
    "geofruit", "geofruitBitten",
}
FORCE_PLAYERS = {
    "gendunenew", "gendunenewalt", "genexpnew", "genexpnewalt", "genpodnew",
    "endsc1", "endsc2", "endsc3", "endsc4", "endsccorpse", "endscfall",
    "dislocationBoneBase", "dislocationBoneBasePros", "dislocationBoneGhost",
    "dislocationBoneGhostPros", "dislocationBoneMove", "dislocationBoneMovePros",
    "hemothoraxFill", "lungFill", "radFill", "materialloss", "veinloop",
    "veinbottom", "veintop", "cargotorso", "peo", "peooverlay", "tacocat",
    "back15", "back15blink1", "back15blink2", "back15dune", "back15milky",
    "back15blink1dune", "back15blink2dune", "back15blink1milky", "back15blink2milky",
}
FORCE_CREATURES = {
    "observer", "penter", "pluh", "weeb", "weh", "jimmy", "moffee", "human",
    "mercend", "xalorisLight", "xaloris",
}
FORCE_LOCATIONS = {
    "icestalagmite", "stalagmite", "stalagmitedark", "bloodsuckerden",
    "bloodsuckerdenlight", "macrofleshrebuilder", "macrofleshrebuilderlights",
    "tutorialtv", "radbarrel", "geyser", "wwmrBackground", "crimsonback",
    "fungalBackground", "grassBackground", "iceBackground", "marbleBackground",
    "rockBackground", "sandBackground", "soilBackground", "steelBackground",
    "wastelandBackground",
}
FORCE_EFFECTS = {
    "swing1", "swing2", "swing3", "swing4", "swing5", "claw", "claw2", "claw3",
    "claw4", "claws", "laser1", "laser2", "laser3", "minigameShrapnel",
    "lavageyseroverlay",
}
FORCE_MISC = {"debug", "Background"}
WOUND_OVERLAYS = {
    "bleeding", "bleedingbandaged", "bloodBroken", "bloodOk", "infection",
    "infectiondown", "infectionup", "internalBleed", "limbBleed", "limbBleeding",
    "limbBleedOuter", "midBleeding", "midBleedingbandaged", "smallbleeding",
    "smallbleedingbandaged", "strongbleed", "strongbleedbandaged",
    "disfiguredExpWound", "eyeGoneExpWound", "selfHarmWound", "suicideWound",
    "brokenbone", "dislocatedbone", "dislocatedBone",
}

# Symptoms, moods and other 20x20 status icons.
STATUS_NAMES = {
    "amputation", "arrythmia", "asleep", "badsleep", "barotrauma", "bentprosthesis",
    "bleeding", "blueheart", "bradycardia", "braindamage", "brokenbone", "brokenneck",
    "brokenribs", "cantbreathe", "cardiacarrest", "chilled", "clawdamage", "cold",
    "concussion", "confused", "death", "depression", "dirty", "dislocatedjaw",
    "dislocatedspine", "dislocation", "drugoverdose", "encumbered", "energized",
    "exertion", "fightorflight", "focused", "gloomy", "happy", "hearingloss",
    "heavybleeding", "hemothorax", "highimmunity", "horrified", "hot", "hunger",
    "hypertension", "hypotension", "hypoventilation", "impairedspeech",
    "impendingdoom", "infected", "internalBleed", "irradiated", "keratinbooster",
    "lastleg", "loosescrews", "lowimmunity", "maxbleeding", "miserable", "mood1",
    "mood2", "mood3", "mood4", "mood5", "mood6", "mood7", "mood8", "moodlast",
    "moodprosthetic", "overdose", "overhydrated", "overweight", "oxygen", "pain",
    "palpitations", "prosthetic", "pulmonaryembolism", "rippedeye", "rippedjaw",
    "rnrs", "sad", "sepsis", "severematerialloss", "shock", "sick", "smallbleeding",
    "stimulants", "stroke", "tachycardia", "thirst", "thoraxdestroyed", "tired",
    "trauma", "unconscious", "underweight", "venom", "wet", "withdrawal",
    "neutral", "veryhappy", "verysad", "statusarrow", "speed1", "speed2", "speed3",
    "speed3big", "moodleglow",
}

# Effects: blood, wounds, particles, overlays.
EFFECT_PREFIXES = (
    "frame_", "blood", "bleed", "infection", "wound", "limbBleed", "limbBleeding",
    "smallbleed", "midBleed", "strongbleed", "maxbleed", "internalBleed",
    "amputate", "shrapnel", "disfiguredExpWound", "eyeGoneExpWound",
)
EFFECT_NAMES = {
    "ashSprite", "blastmark", "coldpuff", "coldpuffopen", "crimsonparticle", "droplet",
    "dustcircle", "hollowvignette", "unconsciousVignette", "blackGradient",
    "uigradientblack", "sightgradient", "sightgradient2", "grad", "wwmrLightmap",
    "ventsBackground", "ventsBackgroundGlow", "wallholes", "bloodBroken", "bloodOk",
    "bloodsac", "blockblood", "clawdamage", "selfHarmWound", "suicideWound",
    "wallblood", "wallbloodhuman", "wallvomit", "vomit", "hemothoraxFill",
    "lungFill", "radFill", "materialloss", "weighticon", "heartmask", "heartmaskflat",
    "jetpacktrail", "spentfuel", "syringefill", "infectiondown", "infectionup",
    "back17", "back17milky", "back18",
}

# HUD / UI. Regexes are anchored to avoid swallowing ordinary items.
UI_EXACT = {
    "bigarrow", "bigbutton", "brightness", "categoryOpen", "categorytools",
    "categoryutilities", "checkmark", "Checkmark", "chipmarker", "chipmarkerleft",
    "chipmarkerright", "Circle", "containerbarfill", "copyicon", "creditsgradient",
    "criticalpanelpiece", "crosshair", "darkenedUiBlockNano", "discord",
    "dunehaggle", "exercisebutton", "exitIcon", "favouriteyes", "favouritenot",
    "genairlines", "grad", "guarddot", "guardline", "haggleIcon", "handswitchL",
    "handswitchR", "hearticon", "inventoryEdge", "itemcraft", "itemcustomize",
    "laserpointer", "liquidacceptcircle", "liquidtransferbar", "liquidtransfercircle",
    "liquidtransferindicator", "localefolder", "locales", "loudwarn", "moodleglow",
    "musicfolder", "pasteicon", "pauseMenuCircle", "pauseMenuDeath", "pauseMenuExit",
    "pauseMenuMerc", "pauseMenuReturn", "pauseMenuSettings", "pinicon", "playicon",
    "playerCircle", "playerpos", "podbutton", "radialBar", "radialDown",
    "radialDownLeft", "radialDownLeftMuted", "radialDownMuted", "radialDownRight",
    "radialDownRightMuted", "radialInnerCircle", "radialUp", "radialUpLeft",
    "radialUpLeftMuted", "radialUpMuted", "radialUpRight", "radialUpRightMuted",
    "radialWorn", "radpos", "recipeListBackToTop", "recipepreviewbackground",
    "repbar", "repbarBack", "resultspage", "saveicon", "screenSkills",
    "screenSkillsGlow", "screenSmallStatic", "screenStatic", "screenTime",
    "searchx", "sellToTrader", "sleepbutton", "sleepbuttonback", "sleepIcon",
    "sleepcircle", "slipbar", "sonar?", "statusarrow", "threatenIcon", "tiling",
    "uiBlock", "uiBlockMini", "uiBlockNano", "uiBlockSmall", "UICheckMark",
    "UIElement8px", "UIFoldoutClosed", "UIFoldoutOpened", "uigradientblack",
    "uihighlight", "UIMask", "uioutline", "uiPoint", "UISprite", "userbarback",
    "userbarfill", "weighticon", "White1px", "whitesquare", "whitesquareanim",
    "wiki", "woundpanel", "woundview", "woundview2", "woundviewAlert",
    "woundviewblock0", "woundviewblock1", "woundviewblock2", "woundviewblock3",
    "woundviewblock4", "woundviewblock5", "aedbutton", "aedline", "aedsideline",
    "manualDefibBattery", "manualDefibCharge", "manualDefibCharging",
    "manualDefibDial", "manualDefibShock", "autopump", "skillBar", "nutrientbar",
    "radbar", "heartmask", "heartmaskflat", "minibarrelback", "minibarrelfill",
    "minibarreltop", "background", "Square", "info", "map?", "locales",
}
UI_REGEX = re.compile(
    r"^(bar[A-Z]|radial|pauseMenu|screen|ui[A-Z]|UI|craftingcategory|iconAtlas_|"
    r"recipe[A-Z]|category[A-Z]|handswitch|favourite|checkmark|Checkmark|"
    r"woundview|woundpanel|criticalpanel|inventoryEdge|resultspage|liquidtransfer|"
    r"containerbarfill|userbar|repbar|skillBar|nutrientbar|slipbar|heartmask|"
    r"manualDefib|minibarrel|radbar|genairlines|moodleglow|darkenedUiBlock|"
    r"whitesquare|White1px|Square|brightness|statusarrow|speed[123]|"
    r"player(pos|Circle)|radpos|guard(dot|line)|localefolder|locales|"
    r"musicfolder|copyicon|pasteicon|info$|wiki$|discord$|saveicon|playicon|"
    r"exitIcon|sleepbutton|sleepIcon|sleepcircle|hearticon|weighticon|haggleIcon|"
    r"threatenIcon|sellToTrader|itemcraft|itemcustomize|categoryOpen)"
)

# Characters, NPCs, body parts.
CHARACTER_PREFIXES = (
    "char", "dune", "experiment", "milky", "milkhead", "duntrader", "exptrader",
    "miltrader", "guard", "securityguard", "corpse", "prosthesis", "steelprosthesis",
    "peglimb", "bentlimb", "bentprosthesis", "dislocatedBone", "fracturedBone",
    "dislocatedbone", "footglass", "abdomen", "armMiddle", "armOutline", "crusMiddle",
    "crusOutline", "footMiddle", "footOutline", "forearmMiddle", "forearmOutline",
    "handMiddle", "handOutline", "headMiddle", "headOuter", "headoutline", "thighMiddle",
    "thighOutline", "thoraxMiddle", "thoraxOutline", "milkhead", "duneOverlay",
)
CHARACTER_NAMES = {
    "char1", "char2", "char3", "char1end", "char2end", "char3end", "char1endcargo",
    "char2endcargo", "char3endcargo", "char1outline", "char2outline", "char3outline",
    "human", "moffee", "jimmy", "dune", "xaloris", "wasteland", "scientist",
    "puppet", "penter", "pluh", "weeb", "weh", "observer", "bloodsuckerden",
    "bloodsuckerdenlight", "blueheart", "blueHeartEmbed", "blueheartembedhealth",
    "internalorgans", "bentlimb", "bentprosthesis", "footglasshealthpanel",
    "hemothoraxFill", "lungFill", "radFill", "materialloss", "selfHarmWound",
    "suicideWound", "dislocatedBoneBase", "dislocatedBoneBasePros",
    "dislocatedBoneGhost", "dislocatedBoneGhostPros", "dislocatedBoneMove",
    "dislocatedBoneMovePros", "prosthesisFill", "prosthesisHole", "prosthesismask",
    "prosthesispile", "prosthesisrepairmain", "prosthesisrepairmainsnapped",
    "shrapnelprosthesis", "shrapnelPiece", "fleshrebuilderhose",
}

CREATURE_NAMES = {
    "alien", "amongus", "amongusglow", "bot", "brownbunny", "bunny", "crystalanimal",
    "frigiant", "friend", "gort", "redfox", "robot", "shark", "snowstrider",
    "spider", "thornback", "thornbackelder", "thornbackyoung", "wallbiter",
    "xaloris", "scrapeater", "skullcrusher", "laserdronefull", "turret", "turretFire",
    "turretLight", "droneArmL", "droneArmR", "droneCamera", "droneCore", "droneLaser",
    "animalcorpse1", "animalcorpse2", "animalflesh", "carcass", "largecarcass",
}

# World objects, plants and structures.
LOCATION_PREFIXES = (
    "back", "christmas", "cactus", "campfire", "crimson", "drillpod", "dropcapsule",
    "geotree", "glowplant", "glowPlant", "glowshroom", "leadbush", "ligherb", "mush",
    "sandvine", "spicevine", "stoneplant", "wallflower", "drybush", "dryfoliage",
    "foliage", "redfoliage", "bananaplant", "ryebulb", "door", "celldoor", "shuttle",
    "tutorialdoor", "tutorialDoor", "ladder", "scaffolding", "grate", "pipeoutside",
    "piston", "shuttleelevator", "sidestabber", "spikeStabber", "rechargingstation",
    "medicalstation", "oilpipe", "spaceheater", "terminal", "tutorialtv", "fan",
    "vents", "wallholes", "ceilingrye", "cavetick", "ceilingturret", "landmine",
    "gunmine", "beartrap", "barbedwire", "wallpaper", "bricks", "concrete",
    "steelplate", "woodpanel", "titaniumsheet", "titaniumslab", "titaniumrod",
    "scrapcube", "trashbag", "trash", "bucket", "jackolantern", "holidaytree",
    "present", "lifepod", "container", "crate", "medcrate", "foodcrate", "table",
    "mattress", "sleepingbag", "campfire", "jumppad", "scaffolding", "oilpipe",
)
LOCATION_NAMES = {
    "Background", "bloodsuckerden", "bloodsuckerdenlight", "barbedwirefence",
    "barbedwirefenceHit", "brokendoor", "doorway", "drillpod", "drillpodbroken",
    "dropcapsule", "dropcapsuleEmission", "highpowereddrillpod",
    "highpowereddrillpodbroken", "lifepodchest", "lifepodheater", "lifepodpump",
    "lifepodshower", "lifepodshowericon", "lifepodtemp", "medcrate", "foodcrate",
    "containercrate", "table", "mattress", "sleepingbag", "sleepingbagopen",
    "campfire", "jumppad", "jumppadLight", "landmine", "landminePressed",
    "beartrap", "beartrapclosed", "beartraplight", "gunmine", "turretrailing",
    "ceilingturretbase", "ceilingturretbaseslim", "ceilingturretlights",
    "ceilingturretlightsslim", "ceilingturretlower", "ceilingturretlowerslim",
    "ceilingturretupper", "ceilingturretupperslim", "drillrepairkit",
    "rechargingstation", "medicalstation", "spaceheater", "spaceheaterlight",
    "terminal", "tutorialtv", "fanblade", "fanlights", "fanmiddle", "shuttleelevator",
    "shuttleDoor", "celldoor", "tutorialdoor", "tutorialDoorFrame",
    "tutorialDoorMain", "brokendoor", "door", "doorway", "ladder", "scaffolding",
    "scaffoldingpack", "grate", "pipeoutside", "pistonbase", "pistonpushy",
    "sidestabberbase", "sidestabberspike", "sidestabberspikeHit",
    "spikeStabberBase", "spikeStabberSpike", "spikeStabberSpikeHit",
    "oilpipe", "radbarrel", "tutorialcamera", "tutorialradio", "tutorialspeaker",
    "christmastree", "christmaslights", "jackolantern", "jackolanternlight",
    "holidaytree", "present", "wallflower", "wallpaper", "bricks", "concrete",
    "steelplate", "woodpanel", "titaniumsheet", "titaniumslab", "titaniumrod",
    "scrapcube", "trashbag", "trash", "bucketofchicken", "bucketofnochicken",
    "mushroomplatform", "mushroomtree", "mushroomrope", "mushroomropeend",
    "mushroomdropper", "mushroomdropperpayload", "mushroombody", "mushroomcap",
    "mushplant", "mushlight", "mushball", "mushpear", "musharm", "musharmwrap",
    "glowPlant", "glowplant", "glowplantfruit", "glowshroom", "geotree",
    "crimsontree", "crimsonbush", "crimsongrass", "drybush", "dryfoliage",
    "foliage", "redfoliage", "leadbush", "ligherb", "ligherbskin", "sandrose",
    "sandvine", "sandvinehook", "sandvinerope", "spicevine", "spicevineglow",
    "spicevineleaf", "stoneplant", "bananaplant", "ryebulb", "frigiantfruit",
    "frigiantfruitbitten", "geofruit", "geofruitBitten", "cactus", "cactusflesh",
}
LOCATION_REGEX = re.compile(
    r"^(back\d|christmas|ceilingturret|celldoor|drillpod|dropcapsule|highpowereddrillpod|"
    r"lifepod|mushroom|mushplant|mushlight|mushball|mushpear|musharm|glowplant|glowPlant|"
    r"sandvine|spicevine|stoneplant|wallflower|crimson|drybush|dryfoliage|redfoliage|"
    r"ligherb|bananaplant|geotree|tutorialdoor|tutorialDoor|shuttle|"
    r"fan(blade|lights|middle)|ceilingrye|cavetick|barbedwire|landmine|beartrap|gunmine|"
    r"piston|sidestabber|spikeStabber|titanium(sheet|slab|rod)|"
    r"container(crate|Back)|jumppad|jackolantern|holidaytree|present$)"
)

# Item-ish words. A large object with one of these stays an item, not a location.
ITEM_WORDS = (
    "bandage", "gauze", "splint", "tourniquet", "syringe", "pill", "drug", "morphine",
    "antibiotic", "antidepressant", "antirad", "antiserum", "ceftriaxone", "fentanyl",
    "naloxone", "naltrexone", "vasopressin", "amiodarone", "streptokinase",
    "nitroprusside", "paincream", "painkiller", "disinfectant", "alcohol", "bleach",
    "saline", "bloodbag", "coagulant", "medkit", "bruisekit", "lockpick", "wrench",
    "knife", "machete", "cleaver", "pickaxe", "shovel", "rake", "sickle", "pitchfork",
    "trowel", "drill", "saw", "hammer", "rifle", "pistol", "shotgun", "ammo", "round",
    "gauge", "battery", "bottle", "canteen", "jar", "can", "food", "meat", "steak",
    "burger", "cake", "soup", "bread", "banana", "orange", "milk", "juice", "tea",
    "coffee", "water", "soda", "candy", "chocolate", "cereal", "pemmican", "pancakes",
    "taco", "popcorn", "chips", "cookies", "bucket", "meal", "fruit", "needle", "wire",
    "rope", "string", "tape", "glue", "cloth", "rag", "leather", "plastic", "rubber",
    "wood", "stone", "rock", "metal", "copper", "titanium", "steel", "iron", "alloy",
    "crystal", "shard", "chunk", "powder", "fuel", "coal", "charcoal", "salt", "soil",
    "sand", "clay", "brick", "scrap", "circuit", "board", "chip", "coil", "fuse",
    "bulb", "lamp", "lantern", "flashlight", "torch", "radio", "camera", "scanner",
    "goggles", "mask", "helmet", "boots", "gloves", "sneakers", "sandal", "armor",
    "pack", "bag", "pouch", "purse", "belt", "scarf", "hoodie", "shirt", "balaclava",
    "blindfold", "earmuffs", "kneepad", "jetpack", "climbing", "grappling", "hook",
    "screwdriver", "tweezers", "multitool", "defibrillator", "autopump", "autoinjector",
    "epda", "geigercounter", "sonargun", "rangefinder", "nanotechscanner",
    "terrainscanner", "toolbox", "container", "crate", "box", "bottle", "flask",
    "herb", "mush", "shroom", "venomgland", "antibiotics", "stimulants", "painkillers",
    "sleepingpills", "antidepressants", "antirad", "antiserum", "ceftriaxone",
    "fentanyl", "naloxone", "naltrexone", "vasopressin", "amiodarone", "heparin",
    "streptokinase", "sodiumnitroprusside", "woundglue", "medicalsuture", "latexgloves",
)


def matches_any(name, words):
    low = name.lower()
    return any(w.lower() in low for w in words)


def classify(row):
    name = row["name"]
    w, h = row["width"], row["height"]
    big = max(w, h)

    # --- drawn / hand-made -------------------------------------------------
    if name.startswith("intro") and (w, h) in ((54, 114), (53, 110)):
        return "drawn", "endings", "sketch ending card"
    if (w, h) == (54, 114) and name in DEATH_CARDS:
        return "drawn", "endings", "sketch death card"
    if DRAWN_HANDS.match(name):
        return "drawn", "players", "first-person hand"
    if name in PAINTED_PLAYERS:
        return "drawn", "players", "painted character"
    if name == "thirdlawdoodle":
        return "drawn", "misc", "doodle"
    if name == "back17dune":
        return "drawn", "effects", "transparent scene mask"
    if name in DRAWN_UI:
        return "drawn", "hud-ui", "painted menu/logo"
    if name in PAINTED_LOCATIONS:
        return "drawn", "locations", "painted scene/backdrop"
    if name in DRAWN_OVERLAYS:
        return "drawn", "effects", "painted overlay"

    # --- pixel art ---------------------------------------------------------
    # Status icons come first: some of their names (happy, bleeding) are reused by
    # items and overlays, but only the icon-sized copy is a status icon.
    if name in STATUS_NAMES and (big <= 30 or name in {"statusarrow", "moodleglow"}):
        return "pixel", "status-icons", "symptom/mood icon"
    if name in FORCE_STATUS:
        return "pixel", "status-icons", "symptom/mood icon"

    # UI before the generic item/character rules.
    if name in UI_EXACT or UI_REGEX.match(name):
        return "pixel", "hud-ui", "UI element"
    if name in {"barBlood", "barBrain", "barFood", "barFoodOrange", "barForce",
                "barLimb", "barThermometer", "barWater", "barWaterOrange"}:
        return "pixel", "hud-ui", "status bar"

    # Explicit corrections.
    if name in FORCE_HUD:
        return "pixel", "hud-ui", "UI element"
    if name in FORCE_ITEMS:
        return "pixel", "items", "item/tool"
    if name in FORCE_PLAYERS:
        return "pixel", "players", "character/body part"
    if name in WOUND_OVERLAYS:
        return "pixel", "players", "wound/body overlay"
    if name in FORCE_CREATURES:
        return "pixel", "creatures", "creature"
    if name in FORCE_LOCATIONS:
        return "pixel", "locations", "world object"
    if name in FORCE_EFFECTS:
        return "pixel", "effects", "effect"
    if name in FORCE_MISC:
        return "pixel", "misc", "debug/placeholder"

    # Effects next: blood and wounds are not items.
    if name.startswith(EFFECT_PREFIXES) or name in EFFECT_NAMES:
        return "pixel", "effects", "effect/overlay"

    # Characters, NPCs and anatomy.
    if name in CHARACTER_NAMES or name.startswith(CHARACTER_PREFIXES):
        # A few small copies are inventory items, not body art.
        if name in {"scarf", "latexgloves", "latexgloves2", "balaclava", "blindfold",
                    "bikeHelmet", "browncap", "dustmask", "earmuffs", "fannypack",
                    "headlamp", "holidayhat", "holidayhatmilky", "hoodiearmdown",
                    "hoodiearmup", "hoodiedown", "hoodiehand", "hoodiethigh",
                    "hoodieup", "kneepad", "legpouch", "mercscarf", "riothelmet",
                    "safetyglasses", "scubaarm", "scubafoot", "scubahead",
                    "scubapelvis", "scubatorso", "sneakers", "tacticalboots",
                    "tacticalgloves", "tornshirtbottom", "tornshirttop", "woodsandals",
                    "autozoomgoggles", "makeshifthelmet", "makeshiftheadlamp",
                    "climbingclaws", "climbingrope", "climbingropextended"}:
            return "pixel", "items", "wearable/equipment"
        if name in {"guarddot", "guardline", "guardhead"}:
            return "pixel", "hud-ui", "guard marker"
        return "pixel", "players", "character/body part"

    if name in CREATURE_NAMES or name.startswith(("drone", "animalcorpse", "thornback")):
        return "pixel", "creatures", "creature"

    # World objects / plants / structures.
    if name in LOCATION_NAMES or LOCATION_REGEX.match(name):
        return "pixel", "locations", "world object/plant"
    if any(name.startswith(p) for p in LOCATION_PREFIXES) and big > 32:
        return "pixel", "locations", "world object/plant"

    # Large things that are clearly inventory items.
    if matches_any(name, ITEM_WORDS):
        return "pixel", "items", "item/tool"

    # Size fallback: gameplay inventory icons are small, scenery is not.
    if big <= 40:
        return "pixel", "items", "small item/icon"
    if big > 120:
        return "pixel", "locations", "large world object"
    return "pixel", "misc", "unclassified"


def main():
    manifest = os.path.join(SPRITES, "manifest.jsonl")
    rows = [json.loads(line) for line in open(manifest, encoding="utf-8")]
    library = os.path.join(SPRITES, "library")
    if os.path.isdir(library):
        shutil.rmtree(library)
    out_rows = []
    counts = Counter()
    for row in rows:
        style, category, reason = classify(row)
        src = os.path.join(SPRITES, "original", row["file"])
        dst_dir = os.path.join(library, style, category)
        os.makedirs(dst_dir, exist_ok=True)
        dst = os.path.join(dst_dir, row["file"])
        shutil.copy2(src, dst)
        item = dict(row)
        item.update(style=style, category=category, reason=reason,
                    library_path=os.path.relpath(dst, SPRITES))
        out_rows.append(item)
        counts[(style, category)] += 1

    out_manifest = os.path.join(SPRITES, "library.jsonl")
    with open(out_manifest, "w", encoding="utf-8") as fh:
        for item in out_rows:
            fh.write(json.dumps(item, ensure_ascii=False) + "\n")

    lines = ["# Sprite library", "",
             "Two top-level styles. Inside each style the same gameplay categories where",
             "they apply. The classification is name/size based, with explicit lists for",
             "the groups that metadata cannot separate (painted scenes, sketch ending",
             "cards, first-person hands).", ""]
    for style in ("pixel", "drawn"):
        lines.append(f"## {style}")
        lines.append("")
        for (s, cat), n in sorted(counts.items()):
            if s == style:
                lines.append(f"- `{cat}` — {n}")
        lines.append("")
    lines.append("## Largest categories, by example names")
    lines.append("")
    by_cat = defaultdict(list)
    for item in out_rows:
        by_cat[(item["style"], item["category"])].append(item["name"])
    for key in sorted(by_cat):
        names = sorted(set(by_cat[key]))
        shown = ", ".join(names[:12])
        lines.append(f"### {key[0]}/{key[1]} ({len(names)} unique names)")
        lines.append("")
        lines.append(shown + (" …" if len(names) > 12 else ""))
        lines.append("")
    with open(os.path.join(library, "README.md"), "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines))

    print(f"library: {library}")
    for (style, cat), n in sorted(counts.items()):
        print(f"  {style:<6} {cat:<14} {n}")
    print(f"manifest: {out_manifest}")
    misc = [r for r in out_rows if r["category"] == "misc"]
    print(f"misc: {len(misc)}")
    for r in misc:
        print(f"  {r['name']:<28} {r['width']}x{r['height']} {r['file']}")


if __name__ == "__main__":
    main()
