"""
Amatsukaze (天津风) voice preset for ptools.tts.gsv.
Maps MP3 files from kcwiki to their corresponding dialogue texts.
This preset can be used with speak_text() from ptools.tts.gsv.
"""

# Reference: https://zh.kcwiki.cn/wiki/%E5%A4%A9%E6%B4%A5%E9%A3%8E
# Voice files downloaded from kcwiki wiki MP3 files.
# Each MP3 corresponds to a voice line with text (Japanese + Chinese).

PRESETS: dict[str, dict[str, str]] = {
    "amatsukaze": {
        "spk_audio": "181-Intro.mp3",   # 音色参考音频（天津风的声音）
        # 提示音频必须短！实测 20.7s 的 LibIntro 提示会吃掉 GPT 生成预算，
        # 长句结尾被截断（「の出番ね」丢失）；1.4s 短提示输出 7.88s ≥ 原音 7.54s，完整。
        "prompt_audio": "181-Sec1.mp3", # 风格参考音频（短句「いい風ね。」）
        "prompt_text": "いい風ね。",
        "label": "舰队收藏 天津风",
    },
}

# Map each 181-xxx MP3 file to its Japanese text (for reference/reference-only).
# These are NOT used by the preset directly, just for documentation.
VOICE_FILES_TEXTS: dict[str, str] = {
    "181-Intro.mp3": "いい風来てる。次世代型駆逐艦のプロトタイプ。あたし、天津風の出番ね。",
    "181-Sec1.mp3": "いい風ね。",
    "181-Sec2.mp3": "どういう風の吹き回しかしら。",
    "181-Sec3.mp3": "やだ、髪は触んないでよ。吹き流しが取れちゃうでしょ。",
    "181-ConstComplete.mp3": "新しい子が来たみたいね。いいけど…",
    "181-Return.mp3": "艦隊帰投ね、お疲れ様。",
    "181-Achievement.mp3": "どんな風なの？フン、まぁまぁね。",
    "181-Equip1.mp3": "あら、いいじゃない。",
    "181-Equip2.mp3": "あたしの連装砲くんの方が、可愛いに決まってるでしょ？",
    "181-DockLightDmg.mp3": "はぁ、疲れた。帰っていい？",
    "181-DockMedDmg.mp3": "お風呂よお風呂。汗臭いのはいや。",
    "181-FleetOrg.mp3": "第十六駆逐隊、天津風。抜錨よ！",
    "181-Sortie.mp3": "二水戦所属は伊達じゃないわ。雪風、ついてらっしゃいな。",
    "181-Battle.mp3": "いい風ね。撃ち方、始めて。",
    "181-Atk1.mp3": "逃がさないわ。",
    "181-Atk2.mp3": "大丈夫、いい風が吹いているもの。",
    "181-NightBattle.mp3": "逃がさないって言ったでしょ。",
    "181-LightDmg1.mp3": "キャアー！",
    "181-LightDmg2.mp3": "や、やったわね…",
    "181-MedDmg.mp3": "あっ、艦首と第一砲塔が…でも、まだこんなんじゃ沈まないんだから…",
    "181-Sunk.mp3": "今度は海に沈むのね…冷たくて…暗いわ…",
    "181-MVP.mp3": "あたし、天津風が功労艦なの？あら、いいじゃない。時津風、どう？",
    "181-Proposal.mp3": "あなた、何に、それ？へへ、私に…ええと、もらってあげてもいいけど…あなた、本当に私でいいの？お…お礼を言うわね。",
    "181-LibIntro.mp3": "陽炎型駆逐艦九番艦の天津風です。次世代の艦隊型駆逐艦のための新型高温高圧缶のテストベッドを務めたのよ。データはしっかりとって、島風に渡したわ。幾多のピンチも頑張って乗り越えたのよ。大変だったんだから。",
    "181-Equip3.mp3": "いい風…",
    "181-Resupply.mp3": "ありがとう、いただくわ。",
    "181-SecWed.mp3": "あなた、時々は休むのよ？それも大切なんだから…もう、聴いてる。もぅ…",
    "181-Idle.mp3": "えっ？あたし、退屈なんかしてないわ。新型缶のデータを取ったり、色々と大変なんだから。ほん、本当よ。",
}