<div dir="rtl" align="right">

# التعريب العربي المستقل — Stardew Valley

**النشر والإصلاحات: [@GKD55](https://t.me/GKD55)**

> الإصدار **1.0.10**: حقوق الناشر @GKD55 في زاوية شاشة العنوان.

![الإصدار](https://img.shields.io/badge/version-1.0.10-green)
![SMAPI](https://img.shields.io/badge/SMAPI-3.18%2B%20%2F%204.x-blue)
![اللعبة](https://img.shields.io/badge/Stardew%20Valley-1.5.6%20%2F%201.6-orange)
![المنصة](https://img.shields.io/badge/platform-PC%20%2F%20Android-lightgrey)

مود تعريب عربي كامل للعبة **Stardew Valley** يعمل عبر SMAPI: الحوارات، القوائم،
أسماء الأغراض وأوصافها، المهام، الرسائل، الأحداث، المهرجانات، وأسماء الشخصيات —
مع ربط صحيح للحروف العربية وخط بكسل عربي (Dg Forsha) لعرضها داخل اللعبة.

> الإصدار **1.0.9** مُجرَّب على الجهاز: زال التقطيع (Lag)، وظهرت فقاعات الكلام
> العربية فوق رؤوس الشخصيات مع صندوقها، وزر «تخطي» صار بالعربية.

## صور من اللعبة

![شاشة العنوان بالعربية](docs/screenshots/title-arabic.png)

![فقاعة كلام عربية وزر تخطي بالعربية](docs/screenshots/screenshot-1.jpg)

![شعار وادي ستارديو](docs/screenshots/logo-arabic.png)

![شاشة العنوان](docs/screenshots/title-screen-arabic.jpg)

![قنوات التلفاز بالعربية](docs/screenshots/tv-arabic.jpg)

![قارئة الطالع بالعربية](docs/screenshots/fortune-arabic.jpg)

![رسالة هدية البذور بالعربية](docs/screenshots/seeds-arabic.jpg)


## المميزات

- ترجمة عربية شاملة: حوارات، قوائم، أغراض، مهام، رسائل، أحداث ومهرجانات.
- ربط حروف عربية صحيح (تشكيل واتجاه من اليمين لليسار) مع خط بكسل عربي.
- فقاعات كلام عربية فوق رؤوس الشخصيات، بصندوقها وذيلها.
- أداء سلس: تخزين مؤقت لتشكيل النصوص بدل إعادة تشكيلها كل إطار.
- اختيار اللغة العربية من قائمة اللغة داخل اللعبة، ويُحفظ تلقائيًا.

## التركيب

1. ثبّت [SMAPI](https://smapi.io) — الإصدار **3.18+** للعبة **1.5.6**، أو **4.x** للعبة **1.6**.
2. حمّل ملف الإصدار `stardew-arabic-v1.0.10.zip` من صفحة **Releases** وفكّ ضغطه.
3. انسخ مجلد `stardew-arabic` كاملًا إلى مجلد `Mods` داخل مجلد اللعبة.
4. شغّل اللعبة عبر SMAPI، ومن قائمة اختيار اللغة اختر **العربية**.
5. يُحفظ اختيارك في `config.json` (`ArabicEnabled: true`) ويُستعاد تلقائيًا.

عند التحديث من إصدار أقدم: احذف مجلد `stardew-arabic` القديم أولًا ثم انسخ الجديد.

## ما الذي تُرجم؟

- حوارات كل الشخصيات (52 ملفًا) وحوارات الزواج — **مكتملة**.
- `Strings/*`: الأغراض (1532 مفتاحًا)، الأسلحة، الأدوات، الأثاث، الملابس، الواجهة، المواقع، الأفلام — **مكتملة**.
- `Data/*`: المهام، الوصفات التلفزيونية، البريد، الملاحظات السرية، الوحوش، الهدايا، الأحذية، القبعات، الأسماك، الإنجازات — **مكتملة**.
- الأحداث والمهرجانات (نصوص الحوارات داخل سكربتات الأحداث) — **مكتملة**.
- خيارات الأسئلة السريعة، عناوين شاشة الاعتمادات (Credits)، وأسماء الأسماك الأسطورية.

## ما الذي يبقى بالإنجليزية عمدًا (وليس نقصًا)

- **أسماء مفاتيح لوحة المفاتيح** في إعدادات التحكم (`LeftShift`، `CapsLock`...) — أسماء تقنية يقرؤها النظام.
- **لغة القزم والجونيمو** — رطانة مقصودة في اللعبة نفسها.
- **أجوبة أسئلة العالِم** — قوائم تُقارَن نصيًا؛ ترجمتها قد تكسر السؤال.
- **أوامر سكربتات الأحداث** (`move`، `speak`، `pause`...) — أوامر تقنية، والحوارات داخلها مترجمة.
- **معرّفات اللعب**: أرقام الأغراض، أكواد `(O)` و`(BC)`، أسماء الغرف والفصول في البيانات — بيانات وليست نص عرض.
- **حرف `G`** بعد أسعار الذهب — رمز العملة في اللعبة، موحّد في كل الواجهة.
- **أسماء الأعلام** مثل `Stardew Valley` و`ConcernedApe`؛ أما في الجمل الظاهرة فتُكتب «جوجا مارت».

## أبرز تغييرات الإصدار 1.0.9

- **إصلاح التقطيع**: كان المود يعيد تشكيل كل نص عربي في كل إطار؛ صار التشكيل
  والالتفاف والترجمات مخزّنة مؤقتًا، فاختفى التقطيع على الجهاز.
- **فقاعات الكلام**: صارت النصوص العربية فوق رؤوس الشخصيات تظهر داخل صندوق
  الفقاعة مع ذيلها (مثل «وقحة!» في مشهد المقدمة).
- **زر «تخطي»** صار يظهر بالعربية بدل `SKIP`.
- إصلاح خط التلميحات (Tooltips) وقياس عرض النص العربي.
- ترجمة خيارات الأسئلة السريعة وعناوين الاعتمادات، وإصلاح رموز الجنس
  (`${Mr.^Ms.}` وأخواتها) إلى مقابلات عربية.
- إزالة رسائل «Skipped editing» الخاصة بالأثاث والقبعات.

## إعادة بناء الـ DLL (للمطوّرين)

الكود المصدري في مجلد `src/` (`ModEntry.cs` + `StardewArabicMod.csproj`).
للبناء بنفسك (تحتاج .NET SDK 8 أو أحدث ونسخة من اللعبة مع SMAPI):

```powershell
dotnet build src/StardewArabicMod.csproj -c Release -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

ثم انسخ `StardewArabicMod.dll` الناتج فوق القديم في مجلد المود.

## الشكر والحقوق

- المود الأصلي والترجمة: **Manus AI**.
- إصلاحات الأداء وفقاعات الكلام وإصدار 1.0.9 والنشر: **Moustafa-devloper**.
- هذه ترجمة من صنع المعجبين، غير تابعة لـ ConcernedApe ولا معتمدة منه.
  لعبة Stardew Valley وأصولها ملك لصاحبها © ConcernedApe.
  الكود المصدري مرخّص MIT — انظر ملف [LICENSE](LICENSE).

---

</div>

# Stardew Valley — Independent Arabic Translation (SMAPI Mod)

**Published & fixes: [@GKD55](https://t.me/GKD55)**

> Version **1.0.10**: publisher credit @GKD55 in the title-screen corner.

![Version](https://img.shields.io/badge/version-1.0.10-green)
![SMAPI](https://img.shields.io/badge/SMAPI-3.18%2B%20%2F%204.x-blue)
![Game](https://img.shields.io/badge/Stardew%20Valley-1.5.6%20%2F%201.6-orange)
![Platform](https://img.shields.io/badge/platform-PC%20%2F%20Android-lightgrey)

A complete Arabic translation mod for **Stardew Valley**, running on SMAPI:
dialogue, menus, item names and descriptions, quests, mail, events, festivals,
and NPC names — with proper Arabic letter joining (shaping + RTL) and an
Arabic pixel font (Dg Forsha) rendered in-game.

> Version **1.0.9** is confirmed working on-device: the lag is fixed, Arabic
> speech bubbles appear above NPCs with their bubble box, and the SKIP button
> shows in Arabic («تخطي»).

## Screenshots

![Arabic title screen](docs/screenshots/title-arabic.png)

![Arabic speech bubble and Arabic skip button](docs/screenshots/screenshot-1.jpg)

![Arabic logo](docs/screenshots/logo-arabic.png)

![Title screen](docs/screenshots/title-screen-arabic.jpg)

![TV channels in Arabic](docs/screenshots/tv-arabic.jpg)

![Fortune teller in Arabic](docs/screenshots/fortune-arabic.jpg)

![Seed gift message in Arabic](docs/screenshots/seeds-arabic.jpg)


## Features

- Full Arabic translation: dialogue, menus, items, quests, mail, events, festivals.
- Correct Arabic shaping and right-to-left rendering with an Arabic pixel font.
- Arabic speech bubbles above NPC heads, including the bubble box and tail.
- Smooth performance: text shaping is cached instead of recomputed every frame.
- Pick Arabic from the in-game language menu; the choice is saved automatically.

## Installation

1. Install [SMAPI](https://smapi.io) — **3.18+** for game **1.5.6**, or **4.x** for game **1.6**.
2. Download `stardew-arabic-v1.0.10.zip` from the **Releases** page and unzip it.
3. Copy the whole `stardew-arabic` folder into the `Mods` folder in your game directory.
4. Launch the game through SMAPI and choose **العربية** (Arabic) in the language menu.
5. Your choice is saved in `config.json` (`ArabicEnabled: true`) and restored automatically.

Updating from an older version: delete the old `stardew-arabic` folder first, then copy the new one.

## What is translated?

- All NPC dialogue (52 files) and marriage dialogue — **complete**.
- `Strings/*`: objects (1,532 keys), weapons, tools, furniture, clothing, UI, locations, movies — **complete**.
- `Data/*`: quests, TV recipes, mail, secret notes, monsters, gift tastes, boots, hats, fish, achievements — **complete**.
- Events and festivals (dialogue inside event scripts) — **complete**.
- Quick-question options, credits headings, and legendary fish names.

## What stays in English on purpose (not a gap)

- **Keyboard key names** in control settings (`LeftShift`, `CapsLock`, ...) — technical names read by the system.
- **Dwarf and Junimo language** — intentional gibberish in the game itself.
- **Scholar quiz answers** — compared as text; translating them could break the quiz.
- **Event script commands** (`move`, `speak`, `pause`, ...) — technical commands; the dialogue inside them is translated.
- **Gameplay identifiers**: item IDs, `(O)` / `(BC)` codes, room and season names in data — data, not display text.
- **The `G` suffix** on gold prices — the game's currency symbol, kept uniform across the UI.
- **Proper names** such as `Stardew Valley` and `ConcernedApe`.

## Changelog — v1.0.9 highlights

- **Lag fixed**: the mod used to re-shape every Arabic string on every frame;
  shaping, wrapping, and translation lookups are now cached.
- **Speech bubbles**: Arabic text above NPC heads now renders inside the
  bubble box with its tail (e.g. «وقحة!» in the intro scene).
- **Skip button** now shows «تخطي» instead of `SKIP`.
- Fixed the tooltip pixel font and Arabic text width measurement.
- Translated quick-question options and credits headings; fixed gender
  tokens (`${Mr.^Ms.}` etc.) to Arabic pairs.
- Removed noisy "Skipped editing" log lines for furniture/hats.

## Building the DLL (developers)

Source lives in `src/` (`ModEntry.cs` + `StardewArabicMod.csproj`).
To build it yourself (.NET SDK 8+ and a game install with SMAPI required):

```powershell
dotnet build src/StardewArabicMod.csproj -c Release -p:GamePath="C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley"
```

Then copy the resulting `StardewArabicMod.dll` over the one in the mod folder.

## Credits & disclaimer

- Original mod and translation: **Manus AI**.
- Performance/bubble fixes, v1.0.9 release, and publishing: **Moustafa-devloper**.
- This is a fan translation. It is not affiliated with or endorsed by
  ConcernedApe. Stardew Valley and its assets belong to their owner,
  © ConcernedApe. The source code is MIT-licensed — see [LICENSE](LICENSE).
