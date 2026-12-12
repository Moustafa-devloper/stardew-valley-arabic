using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.BellsAndWhistles;
using StardewValley.Menus;
using StardewValley.Minigames;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace StardewArabicMod
{
    internal sealed class ModEntry : Mod
    {
        private const string ArabicLabel = "Arabic";
        private static ModEntry Instance;
        private Texture2D arabicButtonTexture;
        private readonly Dictionary<NPC, string> originalNpcDisplayNames = new Dictionary<NPC, string>();
        private Texture2D arabicPixelFontTexture;
        private readonly Dictionary<char, DialogueGlyph> dialogueGlyphs = new Dictionary<char, DialogueGlyph>();
        private int dialogueFontLineHeight = 32;
        private int dialogueFontBase = 27;
        // Runtime SpriteFont built from the DGForsha atlas, used for item
        // hover text so tooltips render in the pixel font instead of the
        // monospace Unifont. Null when the build or its validation fails.
        private SpriteFont tooltipFont;
        private bool tooltipFontTried;
        private Texture2D questFontTexture;
        private readonly Dictionary<char, DialogueGlyph> questGlyphs = new Dictionary<char, DialogueGlyph>();
        private int questFontLineHeight = 28;
        private int questFontBase = 24;
        private static bool grandpaStoryDrawActive;
        private static bool questLogDrawActive;

        private sealed class DialogueGlyph
        {
            public Rectangle Source;
            public int XOffset;
            public int YOffset;
            public int XAdvance;
        }
        private readonly Dictionary<string, Dictionary<string, string>> translations =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<int, string>> numericTranslations =
            new Dictionary<string, Dictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> translationFiles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> textureAssets =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Strings/credits is a List<string> asset, not a dictionary; it
        // used to be skipped entirely, leaving the credits screen in
        // English. Headings/link labels are translated in credits.json,
        // proper names stay as-is.
        private List<string> creditsLines;
        private bool arabicEnabled;
        private ModConfig config;

        /// <summary>
        /// Installs one Harmony patch without letting a single renamed/removed
        /// game method abort the whole mod load. A failed patch is logged and
        /// the remaining patches still install.
        /// </summary>
        private void TryPatch(Harmony harmony, MethodBase original, HarmonyMethod prefix, HarmonyMethod postfix, string label)
        {
            if (original == null)
            {
                this.Monitor.Log($"تخطي باتش غير موجود: {label}", LogLevel.Trace);
                return;
            }
            try
            {
                harmony.Patch(original, prefix, postfix);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"تعذر تثبيت باتش {label}: {ex.Message}", LogLevel.Warn);
            }
        }

        public override void Entry(IModHelper helper)
        {
            Instance = this;
            this.config = helper.ReadConfig<ModConfig>();
            // Set this before content assets are requested so translated assets
            // are available from the first title-screen load after restarting.
            this.arabicEnabled = this.config.ArabicEnabled;
            helper.Events.GameLoop.GameLaunched += (_, __) =>
            {
                if (this.config.ArabicEnabled)
                {
                    this.ApplyArabicRuntime();
                    this.Monitor.Log("تم استعادة اختيار اللغة العربية من config.json.", LogLevel.Info);
                }
            };

            try
            {
                this.arabicButtonTexture = helper.ModContent.Load<Texture2D>("assets/Button.png");
            }
            catch (Exception ex)
            {
                this.arabicButtonTexture = null;
                this.Monitor.Log($"تعذر تحميل زر اللغة العربية (سيظهر الزر كنص): {ex.Message}", LogLevel.Warn);
            }
            this.LoadTranslations(helper.DirectoryPath);
            this.LoadTextureIndex(helper.DirectoryPath);
            helper.Events.Content.AssetRequested += this.OnAssetRequested;

            var harmony = new Harmony("Manus.StardewArabicMod");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(LanguageSelectionMenu), "SetupButtons"),
                null,
                new HarmonyMethod(typeof(ModEntry), nameof(AfterSetupLanguageButtons)),
                "LanguageSelectionMenu.SetupButtons");
            // Dedicated item-description engine for Stardew Valley 1.5.6.
            // Resolve the live item ID and substitute only the localized description.
            MethodInfo objectDescription = AccessTools.Method(typeof(StardewValley.Object), "getDescription");
            if (objectDescription != null)
            {
                this.TryPatch(harmony, objectDescription, null,
                    new HarmonyMethod(typeof(ModEntry), nameof(TranslateObjectDescriptionPostfix)),
                    "Object.getDescription");
                this.Monitor.Log("Dedicated item-description engine installed on Object.getDescription().", LogLevel.Info);
            }
            else
            {
                this.Monitor.Log("Object.getDescription() was not found; dedicated item-description engine could not attach.", LogLevel.Warn);
            }

            MethodInfo objectDisplayName = AccessTools.Method(typeof(StardewValley.Object), "get_DisplayName");
            this.TryPatch(harmony, objectDisplayName, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateObjectDisplayNamePostfix)),
                "Object.get_DisplayName");

            // Crafting menu titles (e.g. "Cobblestone Path", "Chest") do NOT go
            // through Object.get_DisplayName: they come from CraftingRecipe.
            // That is why the crafting page stayed English while the same
            // item's description was already Arabic.
            // On 1.6 DisplayName is a property: patch its getter.
            // On 1.5.6 (this game) DisplayName is a PUBLIC FIELD, set in the
            // constructor from the recipe key, and there is no getter at all
            // (the old patch was skipped in the SMAPI log). So patch the
            // constructor instead and overwrite the field with the Arabic name.
            // Both lookups are by reflection, so a game build without the
            // target simply skips that patch instead of breaking the mod load.
            Type craftingRecipeType = AccessTools.TypeByName("StardewValley.CraftingRecipe");
            MethodInfo craftingDisplayName = null;
            if (craftingRecipeType != null)
            {
                PropertyInfo craftingDisplayNameProperty = AccessTools.Property(craftingRecipeType, "DisplayName");
                craftingDisplayName = craftingDisplayNameProperty != null
                    ? craftingDisplayNameProperty.GetGetMethod()
                    : AccessTools.Method(craftingRecipeType, "get_DisplayName");
            }
            this.TryPatch(harmony, craftingDisplayName, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateCraftingRecipeDisplayNamePostfix)),
                "CraftingRecipe.get_DisplayName");
            ConstructorInfo craftingCtor = craftingRecipeType == null
                ? null
                : AccessTools.Constructor(craftingRecipeType, new[] { typeof(string), typeof(bool) });
            int beforeCraftingCtor = harmony.GetPatchedMethods().Count();
            this.TryPatch(harmony, craftingCtor, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateCraftingRecipeCtorPostfix)),
                "CraftingRecipe..ctor");
            if (harmony.GetPatchedMethods().Count() > beforeCraftingCtor)
                this.Monitor.Log("CraftingRecipe constructor patch installed: recipe titles will use the Arabic item name (1.5.6 DisplayName field).", LogLevel.Info);

            Type furnitureType = AccessTools.TypeByName("StardewValley.Objects.Furniture");
            if (furnitureType != null)
            {
                MethodInfo furnitureName = AccessTools.Method(furnitureType, "loadDisplayName");
                this.TryPatch(harmony, furnitureName, null,
                    new HarmonyMethod(typeof(ModEntry), nameof(TranslateFurnitureNamePostfix)),
                    "Furniture.loadDisplayName");
                MethodInfo furnitureDescription = AccessTools.Method(furnitureType, "loadDescription");
                this.TryPatch(harmony, furnitureDescription, null,
                    new HarmonyMethod(typeof(ModEntry), nameof(TranslateFurnitureDescriptionPostfix)),
                    "Furniture.loadDescription");
            }

            // Shirts and pants (StardewValley.Objects.Clothing) copy their
            // English name/description from Data/Shirts and Data/Pants into
            // fields in LoadData. Their translations live in
            // Strings/Shirts.json and Strings/Pants.json (1.6-style keys),
            // which no code ever read, so every shirt and pant showed
            // English. Translate the fields right after LoadData fills them.
            Type clothingType = AccessTools.TypeByName("StardewValley.Objects.Clothing");
            if (clothingType != null)
            {
                MethodInfo clothingLoadData = AccessTools.Method(clothingType, "LoadData", new[] { typeof(bool) });
                this.TryPatch(harmony, clothingLoadData, null,
                    new HarmonyMethod(typeof(ModEntry), nameof(TranslateClothingLoadDataPostfix)),
                    "Clothing.LoadData");
            }

            Type genericToolType = AccessTools.TypeByName("StardewValley.Tools.GenericTool");
            if (genericToolType != null)
            {
                foreach (string methodName in new[] { "loadDisplayName", "loadDescription" })
                {
                    foreach (MethodInfo method in genericToolType.Assembly.GetTypes()
                        .Where(type => type.Namespace == "StardewValley.Tools")
                        .Select(type => AccessTools.Method(type, methodName))
                        // Skip the abstract base Tool method (e.g. Stackable does
                        // not override loadDisplayName): Harmony cannot patch an
                        // abstract method, and the old code logged a warning for it.
                        .Where(method => method != null && !method.IsAbstract && method.ReturnType == typeof(string)))
                    {
                        this.TryPatch(harmony, method, null,
                            new HarmonyMethod(typeof(ModEntry), nameof(TranslateToolTextPostfix)),
                            $"{method.DeclaringType.FullName}.{methodName}");
                    }
                }
            }

            ConstructorInfo bluePrintCtor = AccessTools.Constructor(typeof(BluePrint), new[] { typeof(string) });
            this.TryPatch(harmony, bluePrintCtor, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateBluePrintPostfix)),
                "BluePrint..ctor");
            MethodInfo carpenterDraw = AccessTools.Method(typeof(CarpenterMenu), "draw", new[] { typeof(SpriteBatch) });
            this.TryPatch(harmony, carpenterDraw,
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeCarpenterDraw)), null,
                "CarpenterMenu.draw");

            MethodInfo questTitleProperty = AccessTools.Method(typeof(StardewValley.Quests.Quest), "get_questTitle");
            this.TryPatch(harmony, questTitleProperty, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateQuestTitlePostfix)),
                "Quest.get_questTitle");
            MethodInfo questNameMethod = AccessTools.Method(typeof(StardewValley.Quests.Quest), "GetName");
            this.TryPatch(harmony, questNameMethod, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateQuestTitlePostfix)),
                "Quest.GetName");
            MethodInfo questDescriptionMethod = AccessTools.Method(typeof(StardewValley.Quests.Quest), "GetDescription");
            this.TryPatch(harmony, questDescriptionMethod, null,
                new HarmonyMethod(typeof(ModEntry), nameof(TranslateQuestDescriptionPostfix)),
                "Quest.GetDescription");

            this.TryPatch(harmony,
                AccessTools.Method(typeof(LanguageSelectionMenu), "receiveLeftClick"),
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeReceiveLanguageClick)),
                new HarmonyMethod(typeof(ModEntry), nameof(AfterReceiveLanguageClick)),
                "LanguageSelectionMenu.receiveLeftClick");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(LanguageSelectionMenu), "draw", new[] { typeof(SpriteBatch) }),
                null,
                new HarmonyMethod(typeof(ModEntry), nameof(AfterDrawLanguageMenu)),
                "LanguageSelectionMenu.draw");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(TitleMenu), "draw", new[] { typeof(SpriteBatch) }),
                null,
                new HarmonyMethod(typeof(ModEntry), nameof(AfterDrawTitleMenu)),
                "TitleMenu.draw");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(SpriteText), "setUpCharacterMap"),
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeSpriteTextSetup)), null,
                "SpriteText.setUpCharacterMap");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(DialogueBox), "draw", new[] { typeof(SpriteBatch) }),
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeDialogueDraw)),
                new HarmonyMethod(typeof(ModEntry), nameof(AfterDialogueDraw)),
                "DialogueBox.draw");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(SpriteText), "drawStringHorizontallyCenteredAt"),
                new HarmonyMethod(typeof(ModEntry), nameof(DrawArabicDialogueNamePrefix)), null,
                "SpriteText.drawStringHorizontallyCenteredAt");
            // The game sizes the speech-bubble box (and other centered UI)
            // with SpriteText.getWidthOfString on the LOGICAL Arabic text.
            // The game's character map has no Arabic advances, so the box
            // was measured wrong. Report the Arabic pixel font's real width
            // for Arabic strings instead.
            this.TryPatch(harmony,
                AccessTools.Method(typeof(SpriteText), "getWidthOfString"),
                null,
                new HarmonyMethod(typeof(ModEntry), nameof(ArabicWidthPostfix)),
                "SpriteText.getWidthOfString");
            MethodInfo questLogDraw = AccessTools.Method(typeof(QuestLog), "draw", new[] { typeof(SpriteBatch) });
            this.TryPatch(harmony, questLogDraw,
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeQuestLogDraw)),
                new HarmonyMethod(typeof(ModEntry), nameof(AfterQuestLogDraw)),
                "QuestLog.draw");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(LetterViewerMenu), "draw", new[] { typeof(SpriteBatch) }),
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeLetterViewerDraw)),
                new HarmonyMethod(typeof(ModEntry), nameof(AfterDialogueDraw)),
                "LetterViewerMenu.draw");
            this.TryPatch(harmony,
                AccessTools.Method(typeof(GrandpaStory), "draw", new[] { typeof(SpriteBatch) }),
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeGrandpaStoryDraw)),
                new HarmonyMethod(typeof(ModEntry), nameof(AfterGrandpaStoryDraw)),
                "GrandpaStory.draw");
            MethodInfo grandpaDrawStringMethod = AccessTools.Method(typeof(SpriteBatch), "DrawString", new[]
            {
                typeof(SpriteFont), typeof(string), typeof(Vector2), typeof(Color), typeof(float),
                typeof(Vector2), typeof(float), typeof(SpriteEffects), typeof(float)
            });
            this.TryPatch(harmony, grandpaDrawStringMethod,
                new HarmonyMethod(typeof(ModEntry), nameof(DrawGrandpaArabicStringPrefix)), null,
                "SpriteBatch.DrawString");
            MethodInfo dialogueDrawStringMethod = AccessTools.Method(typeof(SpriteText), "drawString");
            this.TryPatch(harmony,
                dialogueDrawStringMethod,
                new HarmonyMethod(typeof(ModEntry), nameof(DrawArabicDialoguePrefix)), null,
                "SpriteText.drawString");
            // Some item/quest tooltips use other SpriteText.drawString overloads.
            // Shape the first string argument on every overload, not only the
            // dialogue-compatible signature above.
            foreach (MethodInfo method in typeof(SpriteText).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(method => method != dialogueDrawStringMethod && method.Name == "drawString" && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(string))))
            {
                this.TryPatch(harmony, method,
                    new HarmonyMethod(typeof(ModEntry), nameof(ShapeArabicSpriteTextArgs)), null,
                    $"SpriteText.drawString overload {method}");
            }
            foreach (MethodInfo method in typeof(SpriteBatch).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(method => method.Name == "DrawString" && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(string))))
            {
                this.TryPatch(harmony, method,
                    new HarmonyMethod(typeof(ModEntry), nameof(ShapeArabicSpriteBatchText)), null,
                    $"SpriteBatch.DrawString overload {method}");
            }
            // The hover BODY (category + description) is drawn through the
            // StringBuilder overloads of SpriteBatch.DrawString, which have
            // no string parameter, so the string prefix above never ran on
            // them. That is why item descriptions rendered as reversed base
            // letters while the (string-drawn) title was correct: the
            // description was never shaped at all. Shape the builder's
            // content at draw time, after layout, the same way the string
            // prefix does. Shape is idempotent, so repeated draws are safe.
            foreach (MethodInfo method in typeof(SpriteBatch).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(method => method.Name == "DrawString" && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(StringBuilder))))
            {
                this.TryPatch(harmony, method,
                    new HarmonyMethod(typeof(ModEntry), nameof(ShapeArabicSpriteBatchStringBuilder)), null,
                    $"SpriteBatch.DrawString StringBuilder overload {method}");
            }
            this.TryPatch(harmony,
                AccessTools.Method(typeof(SocialPage), "drawNPCSlot"),
                new HarmonyMethod(typeof(ModEntry), nameof(BeforeDrawSocialNpcSlot)), null,
                "SocialPage.drawNPCSlot");
            // Stardew 1.5.6 item hover panels are laid out by IClickableMenu.drawHoverText.
            // Shape the original logical string BEFORE the game measures/wraps it.
            // This is deliberately separate from the dialogue rendering path.
            int hoverTextPatches = 0;
            foreach (MethodInfo method in typeof(IClickableMenu).GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(method => method.Name == "drawHoverText" && method.GetParameters().Any(parameter => parameter.ParameterType == typeof(string))))
            {
                int before = harmony.GetPatchedMethods().Count();
                this.TryPatch(harmony, method,
                    new HarmonyMethod(typeof(ModEntry), nameof(BeforeDrawHoverText)), null,
                    $"IClickableMenu.drawHoverText overload {method}");
                if (harmony.GetPatchedMethods().Count() > before)
                    hoverTextPatches++;
            }
            this.Monitor.Log($"Item hover-text shaping patches installed: {hoverTextPatches} drawHoverText overload(s).", LogLevel.Info);
            this.Monitor.Log("Arabic text patches installed for DialogueBox/SpriteText and SpriteBatch.DrawString; SocialPage NPC names use the translated NPCNames dictionary.", LogLevel.Info);
            this.Monitor.Log($"Arabic content index: {this.translations.Count} text assets, {this.numericTranslations.Count} structured numeric assets, {this.textureAssets.Count} texture assets.", LogLevel.Info);
            this.Monitor.Log("Item translation targets: ObjectInformation, BigCraftablesInformation, Boots, hats, Fish, and item-linked UI strings. Gameplay IDs and numeric stats are preserved.", LogLevel.Info);

            this.Monitor.Log("Arabic translation mod loaded. Open the language menu and choose العربية.", LogLevel.Info);
        }

        private static void AfterSetupLanguageButtons(LanguageSelectionMenu __instance)
        {
            // Stardew Valley 1.5.6 exposes the built buttons, but not the
            // languageList field introduced by newer game builds. Add the
            // Arabic button using the compatible 1.5.6 menu layout.
            if (__instance.languages == null || __instance.languages.Any(button => button.name == ArabicLabel))
                return;

            if (__instance.languages.Count == 0)
                return;

            ClickableComponent first = __instance.languages[0];
            foreach (ClickableComponent button in __instance.languages)
                button.bounds.Y += first.bounds.Height;

            var arabic = new ClickableComponent(
                new Rectangle(first.bounds.X, first.bounds.Y, first.bounds.Width, first.bounds.Height),
                ArabicLabel,
                null
            );
            __instance.languages.Insert(0, arabic);
        }

        private static bool BeforeReceiveLanguageClick(LanguageSelectionMenu __instance, int x, int y)
        {
            if (__instance.languages != null)
            {
                ClickableComponent arabic = __instance.languages.FirstOrDefault(button => button.name == ArabicLabel);
                if (arabic != null && arabic.containsPoint(x, y))
                {
                    Instance.ActivateArabic();
                    Game1.exitActiveMenu();
                    return false;
                }
            }

            return true;
        }

        private static void AfterReceiveLanguageClick(LanguageSelectionMenu __instance, int x, int y)
        {
            if (Instance == null || __instance.languages == null)
                return;

            ClickableComponent clicked = __instance.languages.FirstOrDefault(button => button.containsPoint(x, y));
            if (clicked != null && clicked.name != ArabicLabel)
                Instance.DeactivateArabicChoice();
        }


        // Publisher credit in the corner of the title screen.
        private static void AfterDrawTitleMenu(SpriteBatch b)
        {
            try
            {
                const string credit = "@GKD55";
                SpriteFont font = Game1.smallFont;
                if (font == null)
                    return;
                Vector2 size = font.MeasureString(credit);
                int width = Game1.uiViewport.Width;
                int height = Game1.uiViewport.Height;
                Vector2 pos = new Vector2(width - size.X - 16, height - size.Y - 12);
                b.DrawString(font, credit, pos + new Vector2(2, 2), Color.Black * 0.6f);
                b.DrawString(font, credit, pos, Color.White);
            }
            catch
            {
                // Credit is cosmetic; never break the title screen.
            }
        }

        private static void AfterDrawLanguageMenu(LanguageSelectionMenu __instance, SpriteBatch b)
        {
            if (Instance == null || Instance.arabicButtonTexture == null || __instance.languages == null)
                return;

            ClickableComponent arabic = __instance.languages.FirstOrDefault(button => button.name == ArabicLabel);
            if (arabic == null)
                return;

            int frameHeight = Instance.arabicButtonTexture.Height / 2;
            // ClickableComponent.label is never set to "hovered" by the game,
            // so the old check could never trigger the hover frame. Use the
            // real mouse position instead.
            bool hovered = false;
            try { hovered = arabic.bounds.Contains(Game1.getMouseX(), Game1.getMouseY()); }
            catch { hovered = false; }
            int sourceY = hovered ? frameHeight : 0;
            b.Draw(
                Instance.arabicButtonTexture,
                arabic.bounds,
                new Rectangle(0, sourceY, Instance.arabicButtonTexture.Width, frameHeight),
                Color.White
            );
        }

        private void ActivateArabic()
        {
            this.config.ArabicEnabled = true;
            this.Helper.WriteConfig(this.config);
            this.ApplyArabicRuntime();
            this.Monitor.Log("تم حفظ اختيار العربية. سيُستعاد تلقائيًا عند تشغيل اللعبة مجددًا.", LogLevel.Info);
        }

        private void DeactivateArabicChoice()
        {
            if (!this.config.ArabicEnabled)
                return;

            this.config.ArabicEnabled = false;
            this.Helper.WriteConfig(this.config);
            this.arabicEnabled = false;
            this.RestoreLoadedNpcDisplayNames();
            this.Monitor.Log("تم حفظ اختيار لغة أخرى. أعد تشغيل اللعبة لتطبيق الخطوط الأصلية بالكامل.", LogLevel.Info);
        }

        private void ApplyArabicRuntime()
        {
            this.arabicEnabled = true;
            // Keep Stardew's original English UI fonts. Arabic UI text is drawn
            // through the local Noto Kufi BMFont atlas below.
            this.LoadArabicPixelFont();
            this.BuildTooltipFont();
            this.LoadQuestFont();
            foreach (string assetName in this.translations.Keys)
                this.Helper.Content.InvalidateCache(assetName);
            foreach (string assetName in this.numericTranslations.Keys)
                this.Helper.Content.InvalidateCache(assetName);
            this.Helper.Content.InvalidateCache("Strings/credits");
            this.Helper.Content.InvalidateCache("Data/ObjectInformation");
            this.Helper.Content.InvalidateCache("Data/BigCraftablesInformation");
            this.Helper.Content.InvalidateCache("Fonts/SmallFont");
            this.Helper.Content.InvalidateCache("Fonts/SpriteFont1");
            // Textures too: the game loads LooseSprites/Cursors into the
            // static Game1.mouseCursors field during startup, before this
            // runtime activation, so without invalidation the vanilla
            // sheet (English SKIP button at src 205,406,22,15, drawn by
            // Event.drawAfterMap) stays cached all session even though
            // the mod ships an Arabic Cursors.png. Invalidate every
            // texture asset, then reload mouseCursors through the content
            // pipeline (which now serves the mod sheet) and refresh the
            // static field the game actually draws from.
            foreach (string assetName in this.textureAssets.Keys)
                this.Helper.Content.InvalidateCache(assetName);
            try
            {
                Texture2D cursors = this.Helper.GameContent.Load<Texture2D>("LooseSprites/Cursors");
                if (cursors != null)
                    Game1.mouseCursors = cursors;
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Couldn't reload Arabic LooseSprites/Cursors: {ex.Message}", LogLevel.Warn);
            }
            this.Monitor.Log("Arabic translations and RTL rendering are enabled.", LogLevel.Info);
        }

        private void LoadArabicPixelFont()
        {
            try
            {
                string fontPath = Path.Combine(this.Helper.DirectoryPath, "assets", "Fonts", "Arabic.fnt");
                string fontXml = File.ReadAllText(fontPath, Encoding.UTF8);
                this.arabicPixelFontTexture = this.Helper.ModContent.Load<Texture2D>("assets/Fonts/Arabic_0.png");

                // Read the exact BMFont atlas rectangles and advances. The
                // previous dialogue renderer used an unrelated Unifont XNB,
                // so changing Arabic.fnt had no effect on dialogue appearance.
                XmlDocument document = new XmlDocument();
                document.LoadXml(fontXml);
                XmlNode common = document.SelectSingleNode("/font/common");
                if (common != null)
                {
                    this.dialogueFontLineHeight = Int32.Parse(common.Attributes["lineHeight"].Value, CultureInfo.InvariantCulture);
                    this.dialogueFontBase = Int32.Parse(common.Attributes["base"].Value, CultureInfo.InvariantCulture);
                }
                this.dialogueGlyphs.Clear();
                XmlNodeList glyphNodes = document.SelectNodes("/font/chars/char");
                foreach (XmlNode node in glyphNodes)
                {
                    XmlAttributeCollection a = node.Attributes;
                    int id = Int32.Parse(a["id"].Value, CultureInfo.InvariantCulture);
                    if (id < Char.MinValue || id > Char.MaxValue) continue;
                    int gx = Int32.Parse(a["x"].Value, CultureInfo.InvariantCulture);
                    int gy = Int32.Parse(a["y"].Value, CultureInfo.InvariantCulture);
                    int gw = Int32.Parse(a["width"].Value, CultureInfo.InvariantCulture);
                    int gh = Int32.Parse(a["height"].Value, CultureInfo.InvariantCulture);
                    this.dialogueGlyphs[(char)id] = new DialogueGlyph
                    {
                        Source = new Rectangle(gx, gy, gw, gh),
                        XOffset = Int32.Parse(a["xoffset"].Value, CultureInfo.InvariantCulture),
                        YOffset = Int32.Parse(a["yoffset"].Value, CultureInfo.InvariantCulture),
                        XAdvance = Int32.Parse(a["xadvance"].Value, CultureInfo.InvariantCulture)
                    };
                }
                int basic = this.dialogueGlyphs.Keys.Count(c => c >= '\u0600' && c <= '\u06ff');
                int presentation = this.dialogueGlyphs.Keys.Count(c => c >= '\ufb50' && c <= '\ufeff');
                this.Monitor.Log($"DGForsha dialogue/TV BMFont restored from Arabic.fnt/Arabic_0.png: {this.dialogueGlyphs.Count} glyphs, lineHeight={this.dialogueFontLineHeight}, base={this.dialogueFontBase} ({basic} Arabic, {presentation} presentation forms).", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Couldn't load Arabic pixel font: {ex.Message}", LogLevel.Error);
            }
        }

        // Item tooltips (and other hover text) are drawn with the game's
        // SpriteFonts, which the mod replaces with a monospace Unifont XNB:
        // Arabic there looks thin and spaced out next to the pixel dialogue
        // font. Build a runtime SpriteFont from the same DGForsha BMFont
        // atlas the dialogue uses, so tooltips render in the game's pixel
        // style. The BMFont's xadvance maps to the SpriteFont cropping
        // width (the advance), and its xoffset/yoffset to the cropping
        // position. Validated before use; if anything about the build looks
        // wrong the mod keeps the Unifont.
        private void BuildTooltipFont()
        {
            if (this.tooltipFont != null || this.tooltipFontTried)
                return;
            this.tooltipFontTried = true;
            try
            {
                if (this.dialogueGlyphs.Count == 0 || this.arabicPixelFontTexture == null)
                    return;
                var glyphBounds = new List<Rectangle>();
                var cropping = new List<Rectangle>();
                var characters = new List<char>();
                foreach (var pair in this.dialogueGlyphs.OrderBy(glyph => glyph.Key))
                {
                    if (pair.Key == '\0')
                        continue;
                    characters.Add(pair.Key);
                    glyphBounds.Add(pair.Value.Source);
                    cropping.Add(new Rectangle(
                        pair.Value.XOffset,
                        pair.Value.YOffset,
                        Math.Max(1, pair.Value.XAdvance),
                        Math.Max(1, pair.Value.Source.Height)));
                }
                // MonoGame's SpriteFont constructor indexes kerning[i] once per
                // glyph while building its glyph table, so an empty kerning list
                // threw "Index was out of range" and the tooltip font never
                // built (SMAPI log, v1.0.2). The Vector3 is not an optional
                // kerning pair: X/Y/Z are the glyph's left bearing, advance
                // width, and right bearing. Passing Vector3.Zero therefore
                // made MeasureString return 0px for both Arabic and Latin
                // (SMAPI log, v1.0.8), even though Arabic.fnt contains both.
                // BMFont xoffset is already carried in the cropping rectangle,
                // so put the full BMFont xadvance in Y.
                var kerning = new List<Vector3>();
                foreach (char character in characters)
                    kerning.Add(new Vector3(0f, Math.Max(1, this.dialogueGlyphs[character].XAdvance), 0f));
                var font = new SpriteFont(
                    this.arabicPixelFontTexture,
                    glyphBounds,
                    cropping,
                    characters,
                    Math.Max(1, this.dialogueFontLineHeight),
                    0f,
                    kerning,
                    '?');
                float arabicWidth = font.MeasureString(ArabicText.Shape("منجل")).X;
                float latinWidth = font.MeasureString("Test 123").X;
                if (arabicWidth > 0 && latinWidth > 0 && arabicWidth < 1000 && latinWidth < 1000)
                {
                    this.tooltipFont = font;
                    this.Monitor.Log($"Tooltip pixel font built from DGForsha: 'منجل' measures {arabicWidth}px, 'Test 123' measures {latinWidth}px.", LogLevel.Info);
                }
                else
                    this.Monitor.Log($"Tooltip pixel font failed validation (Arabic {arabicWidth}px, Latin {latinWidth}px); keeping the Unifont.", LogLevel.Warn);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Tooltip pixel font could not be built ({ex.Message}); keeping the Unifont.", LogLevel.Warn);
            }
        }

        private void LoadQuestFont()
        {
            try
            {
                string fontPath = Path.Combine(this.Helper.DirectoryPath, "assets", "Fonts", "QuestArabic.fnt");
                XmlDocument document = new XmlDocument();
                document.Load(fontPath);
                this.questFontTexture = this.Helper.ModContent.Load<Texture2D>("assets/Fonts/QuestArabic_0.png");
                XmlNode common = document.SelectSingleNode("/font/common");
                if (common != null)
                {
                    this.questFontLineHeight = Int32.Parse(common.Attributes["lineHeight"].Value, CultureInfo.InvariantCulture);
                    this.questFontBase = Int32.Parse(common.Attributes["base"].Value, CultureInfo.InvariantCulture);
                }
                this.questGlyphs.Clear();
                foreach (XmlNode node in document.SelectNodes("/font/chars/char"))
                {
                    XmlAttributeCollection a = node.Attributes;
                    int id = Int32.Parse(a["id"].Value, CultureInfo.InvariantCulture);
                    if (id < Char.MinValue || id > Char.MaxValue) continue;
                    this.questGlyphs[(char)id] = new DialogueGlyph
                    {
                        Source = new Rectangle(Int32.Parse(a["x"].Value, CultureInfo.InvariantCulture), Int32.Parse(a["y"].Value, CultureInfo.InvariantCulture), Int32.Parse(a["width"].Value, CultureInfo.InvariantCulture), Int32.Parse(a["height"].Value, CultureInfo.InvariantCulture)),
                        XOffset = Int32.Parse(a["xoffset"].Value, CultureInfo.InvariantCulture),
                        YOffset = Int32.Parse(a["yoffset"].Value, CultureInfo.InvariantCulture),
                        XAdvance = Int32.Parse(a["xadvance"].Value, CultureInfo.InvariantCulture)
                    };
                }
                this.Monitor.Log($"Separate QuestLog font loaded: {this.questGlyphs.Count} glyphs.", LogLevel.Info);
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Couldn't load QuestLog font: {ex.Message}", LogLevel.Error);
            }
        }

        private static bool BeforeSpriteTextSetup()
        {
            if (Instance == null || !Instance.arabicEnabled)
                return true;

            // Load the dialogue atlas lazily. Keep the game's global SpriteText
            // font and character map intact so English UI text is unaffected.
            if (Instance.arabicPixelFontTexture == null)
                Instance.LoadArabicPixelFont();

            return true;
        }

        private static bool dialogueDrawActive;

        private static void BeforeDialogueDraw()
        {
            // Apply NPC display names only when a dialogue/letter menu
            // OPENS (inactive -> active transition). This prefix runs on
            // every DialogueBox.draw frame, and ApplyLoadedNpcDisplayNames
            // walks every location and every NPC with reflection reads;
            // doing that 60x/second for the whole conversation was pure
            // frame cost. Names do not change mid-dialogue.
            bool wasActive = dialogueDrawActive;
            dialogueDrawActive = Instance != null && Instance.arabicEnabled;
            if (dialogueDrawActive && !wasActive)
                Instance.ApplyLoadedNpcDisplayNames();
        }

        // Reflection lookups are cached per NPC type: ApplyLoadedNpcDisplayNames
        // runs on every dialogue draw, and resolving Property/FieldInfo per NPC
        // per frame was pure overhead.
        private static readonly Dictionary<Type, Tuple<PropertyInfo, FieldInfo>> displayNameAccessors =
            new Dictionary<Type, Tuple<PropertyInfo, FieldInfo>>();

        // Reflection member caches for the per-frame postfixes
        // (getDescription / get_DisplayName / quest title / social page).
        // AccessTools.Field/Property does a reflection search on every
        // call; these run per tooltip/shop/social frame.
        private static readonly Dictionary<string, FieldInfo> FieldCache =
            new Dictionary<string, FieldInfo>(StringComparer.Ordinal);
        private static readonly Dictionary<string, PropertyInfo> PropertyCache =
            new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);

        private static FieldInfo CachedField(Type type, string name)
        {
            string key = type.FullName + "|" + name;
            FieldInfo field;
            if (!FieldCache.TryGetValue(key, out field))
            {
                field = AccessTools.Field(type, name);
                FieldCache[key] = field;
            }
            return field;
        }

        private static PropertyInfo CachedProperty(Type type, string name)
        {
            string key = type.FullName + "|" + name;
            PropertyInfo property;
            if (!PropertyCache.TryGetValue(key, out property))
            {
                property = AccessTools.Property(type, name);
                PropertyCache[key] = property;
            }
            return property;
        }

        // Resolved translation results, cached per item/quest. Translations
        // never change during a session, so re-resolving them (reflection +
        // data-row split + lookup) on every frame was pure overhead.
        private static readonly Dictionary<int, string> DescriptionCache =
            new Dictionary<int, string>();
        private static readonly Dictionary<string, string> DisplayNameCache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<int, string[]> QuestFieldsCache =
            new Dictionary<int, string[]>();
        private static readonly Dictionary<Type, MethodInfo> TryGetValueMethodCache =
            new Dictionary<Type, MethodInfo>();
        private static readonly Dictionary<string, string> RuntimeTextCache =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static bool TryGetDisplayNameAccessor(Type npcType, out PropertyInfo property, out FieldInfo field)
        {
            Tuple<PropertyInfo, FieldInfo> cached;
            if (displayNameAccessors.TryGetValue(npcType, out cached))
            {
                property = cached.Item1;
                field = cached.Item2;
                return property != null || field != null;
            }

            property = AccessTools.Property(npcType, "displayName")
                ?? AccessTools.Property(typeof(Character), "displayName");
            field = property == null
                ? AccessTools.Field(npcType, "displayName") ?? AccessTools.Field(typeof(Character), "displayName")
                : null;
            displayNameAccessors[npcType] = new Tuple<PropertyInfo, FieldInfo>(property, field);
            return property != null || field != null;
        }

        private void ApplyLoadedNpcDisplayNames()
        {
            if (!this.translations.TryGetValue("Strings/NPCNames", out Dictionary<string, string> names))
                return;

            try
            {
                foreach (GameLocation location in Game1.locations)
                {
                    if (location == null || location.characters == null)
                        continue;

                    foreach (NPC npc in location.characters)
                    {
                        if (npc == null || !names.TryGetValue(npc.Name, out string translated) || String.IsNullOrWhiteSpace(translated))
                            continue;

                        PropertyInfo property;
                        FieldInfo field;
                        if (!TryGetDisplayNameAccessor(npc.GetType(), out property, out field))
                            continue;

                        if (property != null && property.CanRead && property.CanWrite)
                        {
                            string current = property.GetValue(npc, null) as string;
                            if (!this.originalNpcDisplayNames.ContainsKey(npc))
                                this.originalNpcDisplayNames[npc] = current ?? npc.Name;
                            if (!String.Equals(current, translated, StringComparison.Ordinal))
                                property.SetValue(npc, translated, null);
                        }
                        else if (field != null)
                        {
                            string current = field.GetValue(npc) as string;
                            if (!this.originalNpcDisplayNames.ContainsKey(npc))
                                this.originalNpcDisplayNames[npc] = current ?? npc.Name;
                            if (!String.Equals(current, translated, StringComparison.Ordinal))
                                field.SetValue(npc, translated);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"تعذر تحديث أسماء الشخصيات في الحوار: {ex.Message}", LogLevel.Trace);
            }
        }

        private void RestoreLoadedNpcDisplayNames()
        {
            foreach (var entry in this.originalNpcDisplayNames.ToArray())
            {
                NPC npc = entry.Key;
                if (npc == null)
                    continue;

                try
                {
                    PropertyInfo property;
                    FieldInfo field;
                    if (!TryGetDisplayNameAccessor(npc.GetType(), out property, out field))
                        continue;

                    if (property != null && property.CanWrite)
                    {
                        property.SetValue(npc, entry.Value, null);
                        continue;
                    }

                    if (field != null)
                        field.SetValue(npc, entry.Value);
                }
                catch (Exception ex)
                {
                    this.Monitor.Log($"تعذر استعادة اسم شخصية: {ex.Message}", LogLevel.Trace);
                }
            }
            this.originalNpcDisplayNames.Clear();
        }

        private static void AfterDialogueDraw()
        {
            dialogueDrawActive = false;
        }

        private static void BeforeLetterViewerDraw()
        {
            BeforeDialogueDraw();
        }

        private static void BeforeGrandpaStoryDraw()
        {
            grandpaStoryDrawActive = Instance != null && Instance.arabicEnabled;
            if (grandpaStoryDrawActive && Instance.arabicPixelFontTexture == null)
                Instance.LoadArabicPixelFont();
        }

        private static void AfterGrandpaStoryDraw()
        {
            grandpaStoryDrawActive = false;
        }

        private static void BeforeQuestLogDraw()
        {
            questLogDrawActive = Instance != null && Instance.arabicEnabled
                && Instance.questFontTexture != null && Instance.questGlyphs.Count > 0;
        }

        private static void AfterQuestLogDraw()
        {
            questLogDrawActive = false;
        }

        private static bool DrawArabicDialogueNamePrefix(SpriteBatch b, string s, int x, int y)
        {
            if (questLogDrawActive)
                return DrawArabicQuestCenteredPrefix(b, s, x, y);
            // NOTE: no dialogueDrawActive gate here. This centered-text path
            // is also how the game draws NPC speech bubbles above heads
            // (textAboveHead, e.g. the intro event's "وقحة!" and the
            // Strings/SpeechBubbles greetings). The old gate returned true
            // outside DialogueBox.draw, so bubble text fell through to the
            // game's SpriteText character map, which has no Arabic glyphs:
            // the bubble box drew but the Arabic text was invisible. Any
            // Arabic centered text should use the Arabic pixel font.
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(s)
                || Instance.dialogueGlyphs.Count == 0 || Instance.arabicPixelFontTexture == null)
                return true;

            if (Instance.translations.TryGetValue("Strings/NPCNames", out Dictionary<string, string> names)
                && names.TryGetValue(s, out string translatedName))
                s = translatedName;
            if (s.IndexOfAny(ArabicText.ArabicLetters) < 0)
                return true;

            DrawArabicLineCentered(b, s, x, y, 0.88f, Color.Black, 1.12f);
            return false;
        }

        // Vanilla scroll (drawBGScroll == 0) and dark-metal (== 2)
        // backgrounds from SpriteText.drawString, replicated from IL:
        // three mouseCursors pieces (left cap, stretched middle, right
        // cap) at layerDepth-0.001, tint White*alpha. Scale is
        // fontPixelZoom when zoom < 3 (Latin small-screen variant),
        // else 4. W = getWidthOfString(placeholder or text).
        private static void DrawScrollBackground(
            SpriteBatch b, string s, string placeHolderScrollWidthText,
            int x, int y, float alpha, float layerDepth, int style, float zoom)
        {
            Texture2D cursors = Game1.mouseCursors;
            if (cursors == null)
                return;
            string widthText = !String.IsNullOrEmpty(placeHolderScrollWidthText)
                ? placeHolderScrollWidthText : s;
            int textWidth = SpriteText.getWidthOfString(widthText, 999999);
            Color tint = Color.White * alpha;
            float depth = layerDepth - 0.001f;
            float scale = zoom < 3f ? zoom : 4f;
            if (style == 2)
            {
                // darkMetal: caps (327,281,3,17)/(333,281,3,17),
                // middle (330,281,1,17) stretched to W+scale.
                b.Draw(cursors, new Vector2(x - 3f * scale, y - 3f * scale),
                    new Rectangle(327, 281, 3, 17), tint, 0f, Vector2.Zero,
                    scale, SpriteEffects.None, depth);
                b.Draw(cursors, new Vector2(x, y - 3f * scale),
                    new Rectangle(330, 281, 1, 17), tint, 0f, Vector2.Zero,
                    new Vector2(textWidth + scale, scale), SpriteEffects.None, depth);
                b.Draw(cursors, new Vector2(x + textWidth + scale, y - 3f * scale),
                    new Rectangle(333, 281, 3, 17), tint, 0f, Vector2.Zero,
                    scale, SpriteEffects.None, depth);
            }
            else
            {
                // scroll: caps (325,318,12,18)/(338,318,12,18),
                // middle (337,318,1,18) stretched to W. Vanilla top
                // offset is -2*zoom in the small variant, -12 at scale 4.
                float top = zoom < 3f ? -2f * zoom : -12f;
                b.Draw(cursors, new Vector2(x - 12f * scale, y + top),
                    new Rectangle(325, 318, 12, 18), tint, 0f, Vector2.Zero,
                    scale, SpriteEffects.None, depth);
                b.Draw(cursors, new Vector2(x, y + top),
                    new Rectangle(337, 318, 1, 18), tint, 0f, Vector2.Zero,
                    new Vector2(textWidth, scale), SpriteEffects.None, depth);
                b.Draw(cursors, new Vector2(x + textWidth, y + top),
                    new Rectangle(338, 318, 12, 18), tint, 0f, Vector2.Zero,
                    scale, SpriteEffects.None, depth);
            }
        }

        // Width of Arabic text in the pixel font at the same 1.12 scale the
        // centered draw path uses, so bubble boxes sized by the game fit
        // the text that is actually drawn. Non-Arabic strings keep the
        // game's own measurement.
        private static void ArabicWidthPostfix(string s, ref int __result)
        {
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(s)
                || Instance.dialogueGlyphs.Count == 0
                || s.IndexOfAny(ArabicText.ArabicLetters) < 0)
                return;
            __result = (int)Math.Ceiling(MeasureFont(ArabicText.Shape(s), 1.12f, Instance.dialogueGlyphs));
        }

        private static bool DrawArabicQuestCenteredPrefix(SpriteBatch b, string s, int x, int y)
        {
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(s)
                || Instance.questGlyphs.Count == 0 || Instance.questFontTexture == null
                || s.IndexOfAny(ArabicText.ArabicLetters) < 0)
                return true;
            DrawArabicLineCenteredWithFont(b, s, x, y, 0.88f, Color.Black, 1.0f, Instance.questGlyphs, Instance.questFontTexture);
            return false;
        }

        private static bool DrawArabicCenteredTextPrefix(
            SpriteBatch b, string s, int x, int y, int characterPosition, int width,
            int height, float alpha, float layerDepth, bool junimoText, int color, int maxWidth)
        {
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(s)
                || Instance.dialogueGlyphs.Count == 0 || Instance.arabicPixelFontTexture == null
                || s.IndexOfAny(ArabicText.ArabicLetters) < 0)
                return true;

            if (characterPosition >= 0 && characterPosition < s.Length)
                s = s.Substring(0, characterPosition);
            if (String.IsNullOrEmpty(s))
                return false;
            Color drawColor = color == -1 ? Color.Black : SpriteText.getColorFromIndex(color);
            drawColor *= alpha;
            DrawArabicLineCentered(b, s, x, y, layerDepth, drawColor, 1.0f);
            return false;
        }

        private static bool DrawGrandpaArabicStringPrefix(
            SpriteBatch __instance,
            SpriteFont spriteFont,
            string text,
            Vector2 position,
            Color color,
            float rotation,
            Vector2 origin,
            float scale,
            SpriteEffects effects,
            float layerDepth)
        {
            if (!grandpaStoryDrawActive || Instance == null || !Instance.arabicEnabled
                || Instance.dialogueGlyphs.Count == 0 || Instance.arabicPixelFontTexture == null
                || String.IsNullOrEmpty(text) || text.IndexOfAny(ArabicText.ArabicLetters) < 0)
                return true;

            float fontScale = 1.12f * Math.Max(0.1f, scale);
            int centerX = Game1.graphics.GraphicsDevice.Viewport.Width / 2;
            DrawArabicLineCentered(__instance, text, centerX, (int)position.Y, layerDepth, color, fontScale);
            return false;
        }

        private static void DrawArabicLineCentered(SpriteBatch b, string logicalText, int centerX, int y, float layerDepth, Color color, float scale)
        {
            if (Instance != null)
                DrawArabicLineCenteredWithFont(b, logicalText, centerX, y, layerDepth, color, scale, Instance.dialogueGlyphs, Instance.arabicPixelFontTexture);
        }

        private static void DrawArabicLineCenteredWithFont(SpriteBatch b, string logicalText, int centerX, int y, float layerDepth, Color color, float scale, Dictionary<char, DialogueGlyph> glyphs, Texture2D texture)
        {
            if (glyphs == null || texture == null || String.IsNullOrEmpty(logicalText))
                return;
            string visual = ArabicText.Shape(logicalText);
            float cursorX = centerX - MeasureFont(visual, scale, glyphs) / 2f;
            foreach (char ch in visual)
            {
                if (glyphs.TryGetValue(ch, out DialogueGlyph glyph))
                {
                    if (glyph.Source.Width > 0 && glyph.Source.Height > 0)
                        b.Draw(texture, new Vector2(cursorX + glyph.XOffset * scale, y + glyph.YOffset * scale), glyph.Source, color, 0f, Vector2.Zero, scale, SpriteEffects.None, layerDepth);
                    cursorX += glyph.XAdvance * scale;
                }
                else
                    cursorX += 8f * scale;
            }
        }

        private static float MeasureFont(string text, float scale, Dictionary<char, DialogueGlyph> glyphs)
        {
            float width = 0f;
            foreach (char ch in text)
                width += (glyphs.TryGetValue(ch, out DialogueGlyph glyph) ? glyph.XAdvance : 8) * scale;
            return width;
        }

        private static bool DrawArabicDialoguePrefix(
            SpriteBatch b,
            ref string s,
            int x,
            int y,
            int characterPosition,
            int width,
            int height,
            float alpha,
            float layerDepth,
            bool junimoText,
            int drawBGScroll,
            string placeHolderScrollWidthText,
            int color,
            SpriteText.ScrollTextAlignment scroll_text_alignment
        )
        {
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(s))
                return true;
            
            if (s.IndexOfAny(ArabicText.ArabicLetters) < 0)
                return true;

            if (Instance.dialogueGlyphs.Count == 0 || Instance.arabicPixelFontTexture == null)
            {
                s = ArabicText.Shape(s);
                return true;
            }

            string visible = s;
            if (characterPosition >= 0 && characterPosition < visible.Length)
                visible = visible.Substring(0, characterPosition);
            if (String.IsNullOrEmpty(visible))
                return false;

            // SpriteText's color parameter is a palette index in 1.5.6,
            // not a packed RGBA value. Resolve through the game's own palette
            // to avoid black/garbled colors in colored dialogue text.
            Color drawColor = color == -1 ? Color.Black : SpriteText.getColorFromIndex(color);
            drawColor *= alpha;
            // drawBGScroll == 1 is the vanilla speech bubble (NPC
            // textAboveHead via drawStringWithScrollCenteredAt). Returning
            // false here replaces the WHOLE vanilla draw, including the
            // white bubble box and tail that SpriteText.drawString draws
            // before the glyphs — that is why v1.0.8 showed Arabic text
            // floating with no bubble. Redraw the exact vanilla pieces
            // (same mouseCursors source rects, offsets, scale and layer
            // depths, verified from the phone StardewValley.dll IL)
            // behind the Arabic text.
            // Vanilla Y shifts (fontPixelZoom is 3 for Latin, 2 on small
            // screens): entry y += (4-zoom)*4 before the background, then
            // text y += (4-zoom)*4 again. Replicate so box and glyphs sit
            // exactly where vanilla puts them.
            float zoom = SpriteText.fontPixelZoom;
            int yShift = zoom < 4f ? (int)((4f - zoom) * 4f) : 0;
            if (drawBGScroll == 1)
            {
                x = DrawSpeechBubbleBackground(b, s, placeHolderScrollWidthText, x, y + yShift, alpha, layerDepth);
                y += 2 * yShift;
            }
            else if (drawBGScroll == 0 || drawBGScroll == 2)
            {
                // Scroll (0) and dark-metal (2) backgrounds are suppressed
                // by this prefix the same way the bubble was; redraw them.
                DrawScrollBackground(b, s, placeHolderScrollWidthText, x, y + yShift, alpha, layerDepth, drawBGScroll, zoom);
                y += 2 * yShift;
            }
            DrawWrappedArabic(b, visible, x, y, width, height, layerDepth, drawColor);
            return false;
        }

        // Vanilla speech-bubble background from SpriteText.drawString
        // (drawBGScroll == 1 branch), replicated piece for piece:
        //   left cap   src (324,299,7,17) at pos + (-7,-3)*4, scale 4
        //   middle     src (331,299,1,17) at pos + (0,-12), scale (W,4)
        //   right cap  src (332,299,7,17) at pos + (W,-12), scale 4
        //   tail       src (341,308,6,5)  at tailPos + (0,52), scale 4
        // where W is the text width and pos is clamped inside the map
        // (28px margin) with the tail clamped to [pos.X, pos.X+W-24].
        // Box pieces draw at layerDepth-0.001, tail at -0.0001, tinted
        // White*alpha, exactly like vanilla. Returns the (possibly
        // clamped) text x so glyphs stay inside the box. No allocations
        // beyond the Vector2/Rectangle structs vanilla itself creates;
        // shaping/measuring go through the existing caches.
        private static int DrawSpeechBubbleBackground(
            SpriteBatch b, string s, string placeHolderScrollWidthText,
            int x, int y, float alpha, float layerDepth)
        {
            Texture2D cursors = Game1.mouseCursors;
            if (cursors == null)
                return x;
            string widthText = !String.IsNullOrEmpty(placeHolderScrollWidthText)
                ? placeHolderScrollWidthText : s;
            // Vanilla measures with getWidthOfString; our postfix reports
            // the Arabic 1.12 pixel-font width there, so this matches the
            // glyphs DrawWrappedArabic renders and the centering the
            // caller already did, with no extra shaping per frame.
            int textWidth = SpriteText.getWidthOfString(widthText, 999999);

            float posX = x;
            float tailX = x;
            try
            {
                GameLocation location = Game1.currentLocation;
                if (location != null && location.map != null
                    && location.map.Layers.Count > 0 && location.map.Layers[0] != null)
                {
                    int minX = 28 - Game1.viewport.X;
                    int maxX = -Game1.viewport.X
                        + location.map.Layers[0].LayerWidth * 64 - 28;
                    if (posX < minX) posX = minX;
                    if (posX + textWidth > maxX) posX = maxX - textWidth;
                    tailX += textWidth / 2;
                    if (tailX < posX) posX += tailX - posX;
                    if (tailX > posX + textWidth - 24f)
                        posX += tailX - (posX + textWidth - 24f);
                    tailX = Utility.Clamp(tailX, posX, posX + textWidth - 24f);
                }
                else
                {
                    tailX += textWidth / 2;
                }
            }
            catch
            {
                // Clamping is cosmetic; never let it break the bubble.
                tailX = posX + textWidth / 2;
            }

            Color tint = Color.White * alpha;
            float boxDepth = layerDepth - 0.001f;
            b.Draw(cursors, new Vector2(posX - 28f, y - 12f),
                new Rectangle(324, 299, 7, 17), tint, 0f, Vector2.Zero, 4f,
                SpriteEffects.None, boxDepth);
            b.Draw(cursors, new Vector2(posX, y - 12f),
                new Rectangle(331, 299, 1, 17), tint, 0f, Vector2.Zero,
                new Vector2(textWidth, 4f), SpriteEffects.None, boxDepth);
            b.Draw(cursors, new Vector2(posX + textWidth, y - 12f),
                new Rectangle(332, 299, 7, 17), tint, 0f, Vector2.Zero, 4f,
                SpriteEffects.None, boxDepth);
            b.Draw(cursors, new Vector2(tailX, y + 52f),
                new Rectangle(341, 308, 6, 5), tint, 0f, Vector2.Zero, 4f,
                SpriteEffects.None, layerDepth - 0.0001f);
            return (int)posX;
        }


        /// <summary>
        /// Dedicated description resolver for Stardew Valley 1.5.6.
        /// It resolves the live object's ID to its original data row, then
        /// substitutes only the localized description returned by getDescription().
        /// </summary>
        private static void TranslateObjectDescriptionPostfix(object __instance, ref string __result)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null)
                return;
            try
            {
                int id;
                if (!TryReadItemId(__instance, out id)) return;
                bool isBigCraftable = TryReadBooleanMember(__instance, "bigCraftable");
                int cacheKey = id * 2 + (isBigCraftable ? 1 : 0);
                string cachedDescription;
                if (DescriptionCache.TryGetValue(cacheKey, out cachedDescription))
                {
                    if (!String.IsNullOrEmpty(cachedDescription))
                        __result = cachedDescription;
                    return;
                }
                string row, description;
                if (isBigCraftable)
                {
                    if (!TryReadGameDataRow("bigCraftablesInformation", id, out row)) return;
                    string[] fields = row.Split('/');
                    if (fields.Length < 5) return;
                    if (!Instance.translations.TryGetValue("Strings/BigCraftables", out Dictionary<string, string> map)) return;
                    description = FindObjectTranslation(map, fields[0].Trim(), "Description");
                }
                else
                {
                    if (!TryReadGameDataRow("objectInformation", id, out row)) return;
                    string[] fields = row.Split('/');
                    if (fields.Length < 6) return;
                    if (!Instance.translations.TryGetValue("Strings/Objects", out Dictionary<string, string> map)) return;
                    description = FindObjectTranslation(map, fields[4].Trim(), "Description");
                    if (String.IsNullOrEmpty(description))
                        description = FindObjectTranslation(map, fields[0].Trim(), "Description");
                }
                if (!String.IsNullOrEmpty(description))
                {
                    // Return the LOGICAL (unshaped) description. The old code
                    // shaped the whole description here, but every UI that
                    // shows it wraps it AFTER this call (the shop panel and
                    // the tooltip both call Game1.parseText on it): wrapping a
                    // pre-shaped string puts its lines in reverse order, so
                    // the Peach Sapling description showed its last sentence
                    // on top in Pierre's shop. The draw-time paths
                    // (SpriteBatch.DrawString, SpriteText.drawString) shape
                    // each wrapped line, so shaping belongs there, not here.
                    __result = description;
                }
                // Cache hits and misses alike: translations are static for
                // the session. (No per-call Monitor.Log here: the old Trace
                // log interpolated a string on every tooltip frame.)
                DescriptionCache[cacheKey] = description;
            }
            catch (Exception ex)
            {
                Instance.Monitor.Log($"Dedicated item-description engine skipped an item safely: {ex.Message}", LogLevel.Trace);
            }
        }

        private static void TranslateObjectDisplayNamePostfix(object __instance, ref string __result)
        {
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(__result))
                return;
            string cachedName;
            if (DisplayNameCache.TryGetValue(__result, out cachedName))
            {
                if (!String.IsNullOrEmpty(cachedName))
                    __result = cachedName;
                return;
            }
            if (!Instance.translations.TryGetValue("Strings/Objects", out Dictionary<string, string> map))
                return;
            string translated = FindObjectTranslation(map, __result, "Name");
            DisplayNameCache[__result] = translated;
            if (!String.IsNullOrEmpty(translated))
                __result = translated;
        }

        private static void TranslateCraftingRecipeDisplayNamePostfix(object __instance, ref string __result)
        {
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(__result))
                return;
            // Already Arabic: nothing to translate.
            if (__result.IndexOfAny(ArabicText.ArabicLetters) >= 0)
                return;
            if (Instance.translations.TryGetValue("Strings/Objects", out Dictionary<string, string> map))
            {
                string translated = FindObjectTranslation(map, __result, "Name");
                if (!String.IsNullOrEmpty(translated))
                {
                    __result = translated;
                    return;
                }
            }
            if (Instance.translations.TryGetValue("Strings/BigCraftables", out Dictionary<string, string> bigMap))
            {
                string translated = FindObjectTranslation(bigMap, __result, "Name");
                if (!String.IsNullOrEmpty(translated))
                    __result = translated;
            }
        }

        // 1.5.6: CraftingRecipe.DisplayName is a public field, not a property.
        // The constructor sets it from the recipe key (English on an English
        // locale). Overwrite it with the Arabic item name so the mobile
        // crafting page and the level-up menu draw it in Arabic. The recipe
        // description is already translated through ObjectInformation /
        // BigCraftablesInformation. Reflection is used for both read and
        // write so a 1.6 build (where DisplayName is a property) does not
        // break on a missing field.
        private static void TranslateCraftingRecipeCtorPostfix(object __instance)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null)
                return;
            try
            {
                Type recipeType = __instance.GetType();
                string key = AccessTools.Field(recipeType, "name")?.GetValue(__instance) as string;
                if (String.IsNullOrEmpty(key))
                    return;
                string current = AccessTools.Field(recipeType, "DisplayName")?.GetValue(__instance) as string;
                if (String.IsNullOrEmpty(current))
                {
                    PropertyInfo prop = AccessTools.Property(recipeType, "DisplayName");
                    if (prop != null && prop.CanRead)
                        current = prop.GetValue(__instance, null) as string;
                }
                if (!String.IsNullOrEmpty(current) && current.IndexOfAny(ArabicText.ArabicLetters) >= 0)
                    return;
                string translated = null;
                if (Instance.translations.TryGetValue("Strings/Objects", out Dictionary<string, string> map))
                    translated = FindObjectTranslation(map, key, "Name");
                if (String.IsNullOrEmpty(translated)
                    && Instance.translations.TryGetValue("Strings/BigCraftables", out Dictionary<string, string> bigMap))
                    translated = FindObjectTranslation(bigMap, key, "Name");
                if (String.IsNullOrEmpty(translated))
                    return;
                FieldInfo field = AccessTools.Field(recipeType, "DisplayName");
                if (field != null)
                    field.SetValue(__instance, translated);
                else
                {
                    PropertyInfo prop = AccessTools.Property(recipeType, "DisplayName");
                    if (prop != null && prop.CanWrite)
                        prop.SetValue(__instance, translated, null);
                }
            }
            catch (Exception ex)
            {
                Instance.Monitor.Log($"CraftingRecipe title translation skipped safely: {ex.Message}", LogLevel.Trace);
            }
        }

        private static void TranslateFurnitureNamePostfix(ref string __result)
        {
            if (Instance != null && Instance.arabicEnabled)
            {
                string translated = TranslateRuntimeText(__result);
                if (!String.IsNullOrEmpty(translated))
                    __result = translated;
            }
        }

        private static void TranslateFurnitureDescriptionPostfix(ref string __result)
        {
            // Leave the description logical: the tooltip wraps it after this
            // call, and wrapping a pre-shaped string reverses its lines.
            // (The name postfix already returns logical text.)
            if (Instance != null && Instance.arabicEnabled && !String.IsNullOrEmpty(__result)
                && __result.IndexOfAny(ArabicText.ArabicLetters) >= 0)
            {
                // No-op by design: the description stays logical so the
                // draw-time prefixes shape each wrapped line.
            }
        }

        // Built once, not on every draw call: the old code allocated this
        // dictionary on every TranslateRuntimeText call, which runs in the
        // hot SpriteText.drawString path.
        private static readonly Dictionary<string, string> directRuntimeTranslations =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "Shipping Bin", "صندوق الشحن" },
                { "Throw items inside to sell them overnight.", "ضع العناصر هنا لشحنها وبيعها ليلًا." },
                { "Basic Window", "نافذة عادية" },
                { "Small Window", "نافذة صغيرة" },
                { "Oak Chain", "سلسلة من خشب البلوط" },
                { "Oak Bench", "مقعد من خشب البلوط" },
                { "Wood Path", "ممر خشبي" },
                { "Build", "بناء" },
                { "Demolish", "هدم" },
                { "Move", "نقل" }
            };

        private static string TranslateRuntimeText(string value)
        {
            if (Instance == null || String.IsNullOrEmpty(value) || value.Length < 2)
                return value;
            // Called from the SpriteText.drawString prefix (per drawn string,
            // per frame): cache results and strip non-alphanumerics manually
            // instead of Regex.Replace on every call.
            string cached;
            if (RuntimeTextCache.TryGetValue(value, out cached))
                return cached;
            var keyBuilder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                    keyBuilder.Append(c);
            }
            string key = keyBuilder.ToString();
            string result = value;
            if (key.Length > 0
                && Instance.translations.TryGetValue("Strings/Furniture", out Dictionary<string, string> furniture)
                && furniture.TryGetValue(key, out string furnitureValue) && !String.IsNullOrEmpty(furnitureValue))
                result = furnitureValue;
            else if (directRuntimeTranslations.TryGetValue(value, out string direct))
                result = direct;
            if (RuntimeTextCache.Count >= 4096)
                RuntimeTextCache.Clear();
            RuntimeTextCache[value] = result;
            return result;
        }

        private static void TranslateToolTextPostfix(object __instance, MethodBase __originalMethod, ref string __result)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null || String.IsNullOrEmpty(__result))
                return;
            // A throw here would break the caller's tooltip (e.g. the Scythe
            // hover panel), so never let the lookup fail the item: on any
            // error, leave the game's own value untouched.
            try
            {
            if (!Instance.translations.TryGetValue("Strings/Tools", out Dictionary<string, string> map))
                return;

            string type = __instance.GetType().Name;
            int level = 0;
            for (Type current = __instance.GetType(); current != null; current = current.BaseType)
            {
                FieldInfo levelField = CachedField(current, "upgradeLevel");
                if (levelField == null)
                    continue;
                try { level = Convert.ToInt32(levelField.GetValue(__instance), CultureInfo.InvariantCulture); }
                catch { level = 0; }
                break;
            }

            bool description = __originalMethod != null && __originalMethod.Name.IndexOf("Description", StringComparison.OrdinalIgnoreCase) >= 0;
            string suffix = description ? "Description" : "Name";
            string material = level == 1 ? "Copper" : level == 2 ? "Steel" : level == 3 ? "Gold" : level >= 4 ? "Iridium" : null;
            string[] candidates = material == null
                ? new[] { type + "_" + suffix }
                : new[] { type + "_" + material + "_" + suffix, type + "_" + suffix };

            // Return the LOGICAL (unshaped) translation. The old code shaped
            // it here, but the tooltip wraps the description with
            // Game1.parseText AFTER this call, and wrapping a pre-shaped
            // string puts its lines in reverse order (the same bug the shop
            // description and the Object descriptions had). Each wrapped line
            // is shaped at draw time by the DrawString prefixes.
            foreach (string key in candidates)
            {
                if (map.TryGetValue(key, out string value) && !String.IsNullOrEmpty(value))
                {
                    __result = value;
                    return;
                }
            }

            // Weapons are not tools by type name: a Scythe is a MeleeWeapon,
            // a Slingshot is a Slingshot, a Return Scepter is a Wand. Their
            // loadDisplayName/loadDescription read Data/weapons, and the
            // type-based keys above ("MeleeWeapon_Name", "Wand_Name") do not
            // exist. Look them up by the item's own name instead:
            // "Scythe" -> Strings/Weapons "Scythe_Name", "Return Scepter" ->
            // Strings/Tools "ReturnScepter_Name". This is why the Scythe
            // tooltip stayed fully English while the other tools translated.
            string itemName = null;
            try { itemName = (__instance as Tool)?.Name; } catch { itemName = null; }
            if (String.IsNullOrEmpty(itemName))
                return;
            // FindObjectTranslation compares normalized keys, because
            // NormalizeObjectKey lowercases: the old code looked up
            // TryGetValue("scythe_Name") against the JSON key "Scythe_Name"
            // and missed every time, so the Scythe stayed English even
            // though the translation was already in Strings/Weapons.json.
            string weaponValue = null;
            if (Instance.translations.TryGetValue("Strings/Weapons", out Dictionary<string, string> weaponMap))
                weaponValue = FindObjectTranslation(weaponMap, itemName, suffix);
            if (!String.IsNullOrEmpty(weaponValue))
            {
                __result = weaponValue;
                return;
            }
            string toolValue = FindObjectTranslation(map, itemName, suffix);
            if (!String.IsNullOrEmpty(toolValue))
            {
                __result = toolValue;
                return;
            }
            }
            catch (Exception ex)
            {
                Instance.Monitor.Log($"Tool translation skipped: {ex.Message}", LogLevel.Trace);
            }
        }

        // Translate a shirt/pant right after Clothing.LoadData copies its
        // English name and description from the data row. The lookup matches
        // by the English name (normalized): the map keys are 1.6-style
        // internal names ("80sShirt_Name_Male", "BaggyPants_Name"), and the
        // English display name normalizes to the same base ("80's Shirt" ->
        // "80sshirt"). LoadData overwrites the fields from the data on every
        // call, so this stays correct when it runs again; if the name is
        // already Arabic, leave it alone.
        private static void TranslateClothingLoadDataPostfix(object __instance)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null)
                return;
            try
            {
                Type clothingType = __instance.GetType();
                FieldInfo displayNameField = AccessTools.Field(clothingType, "displayName");
                FieldInfo descriptionField = AccessTools.Field(clothingType, "description");
                FieldInfo clothesTypeField = AccessTools.Field(clothingType, "clothesType");
                if (displayNameField == null || descriptionField == null)
                    return;
                string displayName = displayNameField.GetValue(__instance) as string;
                if (String.IsNullOrEmpty(displayName) || displayName.IndexOfAny(ArabicText.ArabicLetters) >= 0)
                    return;
                int clothesType = -1;
                if (clothesTypeField != null)
                {
                    try { clothesType = Convert.ToInt32(clothesTypeField.GetValue(__instance), CultureInfo.InvariantCulture); }
                    catch { clothesType = -1; }
                }
                bool isMale = true;
                try { isMale = Game1.player == null || Game1.player.IsMale; } catch { isMale = true; }
                // 0 = shirt, 1 = pants. Try the matching map first.
                string[] mapNames = clothesType == 1
                    ? new[] { "Strings/Pants", "Strings/Shirts" }
                    : new[] { "Strings/Shirts", "Strings/Pants" };
                foreach (string mapName in mapNames)
                {
                    if (!Instance.translations.TryGetValue(mapName, out Dictionary<string, string> map))
                        continue;
                    if (TryFindClothingTranslation(map, displayName, isMale, out string arabicName, out string arabicDescription))
                    {
                        if (!String.IsNullOrEmpty(arabicName))
                            displayNameField.SetValue(__instance, arabicName);
                        if (!String.IsNullOrEmpty(arabicDescription))
                            descriptionField.SetValue(__instance, arabicDescription);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Instance.Monitor.Log($"Clothing translation skipped: {ex.Message}", LogLevel.Trace);
            }
        }

        // Clothing lookup results, cached: the search below scans the whole
        // Shirts/Pants map twice with a Regex.Replace per key, and
        // Clothing.LoadData can run for many items on save load.
        private static readonly Dictionary<string, Tuple<string, string>> ClothingCache =
            new Dictionary<string, Tuple<string, string>>(StringComparer.Ordinal);

        private static bool TryFindClothingTranslation(Dictionary<string, string> map, string englishName, bool isMale, out string arabicName, out string arabicDescription)
        {
            arabicName = null;
            arabicDescription = null;
            if (map == null || String.IsNullOrEmpty(englishName))
                return false;
            string cacheKey = englishName + "|" + (isMale ? "M" : "F") + "|" + map.Count;
            Tuple<string, string> cachedClothing;
            if (ClothingCache.TryGetValue(cacheKey, out cachedClothing))
            {
                arabicName = cachedClothing.Item1;
                arabicDescription = cachedClothing.Item2;
                return !String.IsNullOrEmpty(arabicName) || !String.IsNullOrEmpty(arabicDescription);
            }
            bool found = TryFindClothingTranslationUncached(map, englishName, isMale, out arabicName, out arabicDescription);
            ClothingCache[cacheKey] = new Tuple<string, string>(arabicName, arabicDescription);
            return found;
        }

        private static bool TryFindClothingTranslationUncached(Dictionary<string, string> map, string englishName, bool isMale, out string arabicName, out string arabicDescription)
        {
            arabicName = null;
            arabicDescription = null;
            string target = NormalizeObjectKey(englishName);
            // Pass 1: find the best matching base name. An exact match wins;
            // otherwise the shortest base that starts with the English name
            // (dyeable variants like "HighWaistedShirt_DyeableTop" share the
            // displayed name "High Waisted Shirt").
            string bestBase = null;
            foreach (string key in map.Keys)
            {
                string baseName = ClothingKeyBase(key);
                if (baseName == null)
                    continue;
                string normalized = StripClothingVariant(NormalizeObjectKey(baseName));
                if (normalized == target)
                {
                    bestBase = normalized;
                    break;
                }
                if (normalized.StartsWith(target, StringComparison.Ordinal)
                    && (bestBase == null || normalized.Length < bestBase.Length))
                    bestBase = normalized;
            }
            if (bestBase == null)
                return false;
            // Pass 2: collect the entries for that base.
            string nameMale = null, nameFemale = null, namePlain = null, description = null;
            foreach (var pair in map)
            {
                string baseName = ClothingKeyBase(pair.Key);
                if (baseName == null || StripClothingVariant(NormalizeObjectKey(baseName)) != bestBase)
                    continue;
                if (pair.Key.EndsWith("_Name_Male", StringComparison.Ordinal)) nameMale = pair.Value;
                else if (pair.Key.EndsWith("_Name_Female", StringComparison.Ordinal)) nameFemale = pair.Value;
                else if (pair.Key.EndsWith("_Description", StringComparison.Ordinal)) description = pair.Value;
                else if (pair.Key.EndsWith("_Name", StringComparison.Ordinal)) namePlain = pair.Value;
            }
            string chosen = isMale ? (nameMale ?? namePlain ?? nameFemale) : (nameFemale ?? namePlain ?? nameMale);
            if (!String.IsNullOrEmpty(chosen))
                arabicName = StripGenderSuffix(chosen);
            arabicDescription = description;
            return !String.IsNullOrEmpty(arabicName) || !String.IsNullOrEmpty(arabicDescription);
        }

        private static string ClothingKeyBase(string key)
        {
            if (key.EndsWith("_Name_Male", StringComparison.Ordinal)) return key.Substring(0, key.Length - "_Name_Male".Length);
            if (key.EndsWith("_Name_Female", StringComparison.Ordinal)) return key.Substring(0, key.Length - "_Name_Female".Length);
            if (key.EndsWith("_Description", StringComparison.Ordinal)) return key.Substring(0, key.Length - "_Description".Length);
            if (key.EndsWith("_Name", StringComparison.Ordinal)) return key.Substring(0, key.Length - "_Name".Length);
            return null;
        }

        // Variant suffixes are not part of the displayed name:
        // "BandanaShirt_1195" -> "bandanashirt", and the dyeable variants
        // ("HighWaistedShirt_DyeableTop") share the plain shirt's name.
        private static string StripClothingVariant(string normalized)
        {
            string result = Regex.Replace(normalized, @"\d+$", "");
            int dyeable = result.IndexOf("dyeable", StringComparison.Ordinal);
            if (dyeable >= 0)
                result = result.Substring(0, dyeable);
            return result;
        }

        // A few shirt names carry "(ذكر)" / "(انثى)" to tell the 1.6
        // Male/Female variants apart; 1.5.6 shows one name, so drop it.
        private static string StripGenderSuffix(string name)
        {
            if (String.IsNullOrEmpty(name))
                return name;
            return Regex.Replace(name, @"\s*\((ذكر|انثى|أنثى)\)\s*$", "").Trim();
        }

        private static void TranslateBluePrintPostfix(BluePrint __instance)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null || String.IsNullOrEmpty(__instance.name))
                return;
            if (!Instance.translations.TryGetValue("Strings/Buildings", out Dictionary<string, string> map))
                return;
            string key = NormalizeBuildingKey(__instance.name);
            if (map.TryGetValue(key + "_Name", out string name) && !String.IsNullOrEmpty(name))
                __instance.displayName = name;
            if (map.TryGetValue(key + "_Description", out string description) && !String.IsNullOrEmpty(description))
                __instance.description = description;
        }

        private static void BeforeCarpenterDraw(CarpenterMenu __instance)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null)
                return;
            try
            {
                BluePrint blueprint = __instance.CurrentBlueprint;
                if (blueprint != null)
                    TranslateBluePrintPostfix(blueprint);
            }
            catch (Exception ex)
            {
                Instance.Monitor.Log($"تعذر تطبيق ترجمة مخطط المبنى أثناء الرسم: {ex.Message}", LogLevel.Trace);
            }
        }

        private static string NormalizeBuildingKey(string value)
        {
            if (String.IsNullOrEmpty(value))
                return value;
            string key = Regex.Replace(value, "[^A-Za-z0-9]", "");
            if (key.Equals("FishPond", StringComparison.OrdinalIgnoreCase)) return "FishPond";
            if (key.Equals("BigFishPond", StringComparison.OrdinalIgnoreCase)) return "FishPond";
            return key;
        }

        private static void TranslateQuestTitlePostfix(object __instance, ref string __result)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null)
                return;
            if (!TryReadQuestId(__instance, out int id) || !TryGetQuestFields(id, out string[] fields) || fields.Length < 2)
                return;
            if (!String.IsNullOrEmpty(fields[1]))
                __result = fields[1];
        }

        private static void TranslateQuestDescriptionPostfix(object __instance, ref string __result)
        {
            if (Instance == null || !Instance.arabicEnabled || __instance == null)
                return;
            if (!TryReadQuestId(__instance, out int id) || !TryGetQuestFields(id, out string[] fields) || fields.Length < 3)
                return;
            if (!String.IsNullOrEmpty(fields[2]))
                __result = fields[2];
        }

        private static bool TryReadQuestId(object quest, out int id)
        {
            id = -1;
            FieldInfo field = CachedField(quest.GetType(), "id");
            object value = field == null ? null : field.GetValue(quest);
            if (value == null)
                return false;
            try
            {
                id = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return Int32.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
            }
        }

        private static bool TryGetQuestFields(int id, out string[] fields)
        {
            if (QuestFieldsCache.TryGetValue(id, out fields))
                return fields != null;
            fields = null;
            if (Instance == null || !Instance.numericTranslations.TryGetValue("Data/Quests", out Dictionary<int, string> quests))
                return false;
            if (!quests.TryGetValue(id, out string translated) || String.IsNullOrEmpty(translated))
            {
                QuestFieldsCache[id] = null;
                return false;
            }
            fields = translated.Split('/');
            QuestFieldsCache[id] = fields.Length >= 2 ? fields : null;
            return fields.Length >= 2;
        }

        private static bool TryReadItemId(object instance, out int id)
        {
            id = -1;
            Type type = instance.GetType();
            PropertyInfo property = CachedProperty(type, "ParentSheetIndex");
            object value = property != null ? property.GetValue(instance, null) : null;
            if (value == null)
            {
                FieldInfo field = CachedField(type, "ParentSheetIndex") ?? CachedField(type, "parentSheetIndex");
                if (field != null) value = field.GetValue(instance);
            }
            return value != null && Int32.TryParse(value.ToString(), out id) && id >= 0;
        }

        private static bool TryReadBooleanMember(object instance, string name)
        {
            Type type = instance.GetType();
            PropertyInfo property = CachedProperty(type, name);
            if (property != null)
            {
                object value = property.GetValue(instance, null);
                if (value is bool) return (bool)value;
            }
            FieldInfo field = CachedField(type, name);
            if (field != null)
            {
                object value = field.GetValue(instance);
                if (value is bool) return (bool)value;
            }
            return false;
        }

        private static bool TryReadGameDataRow(string fieldName, int id, out string row)
        {
            row = null;
            FieldInfo field = CachedField(typeof(Game1), fieldName);
            object dictionary = field != null ? field.GetValue(null) : null;
            if (dictionary == null)
            {
                PropertyInfo property = CachedProperty(typeof(Game1), fieldName);
                if (property != null) dictionary = property.GetValue(null, null);
            }
            if (dictionary == null) return false;
            MethodInfo tryGetValue;
            if (!TryGetValueMethodCache.TryGetValue(dictionary.GetType(), out tryGetValue))
            {
                tryGetValue = dictionary.GetType().GetMethod("TryGetValue");
                TryGetValueMethodCache[dictionary.GetType()] = tryGetValue;
            }
            if (tryGetValue == null || tryGetValue.GetParameters().Length != 2) return false;
            object[] args = new object[] { id, null };
            object found = tryGetValue.Invoke(dictionary, args);
            if (!(found is bool) || !(bool)found || args[1] == null) return false;
            row = args[1] as string;
            return !String.IsNullOrEmpty(row);
        }

        private static void BeforeDrawHoverText(object[] __args)
        {
            if (Instance == null || !Instance.arabicEnabled || __args == null)
                return;

            // Find the actual hover body by parameter type, not by a hard-coded
            // argument index: overload layouts differ between game builds.
            // Do NOT shape the whole hover text here. drawHoverText wraps it
            // with Game1.parseText after this prefix runs, and wrapping a
            // pre-shaped string puts its lines in reverse order (the same
            // bug the shop description had). The text stays logical through
            // layout; each wrapped line is shaped at draw time by the
            // SpriteBatch.DrawString prefix. This prefix only detects Arabic
            // hover text so the font swap below can run.
            bool shaped = false;
            for (int i = 0; i < __args.Length; i++)
            {
                if (!(__args[i] is string value) || String.IsNullOrEmpty(value))
                    continue;

                if (value.IndexOfAny(ArabicText.ArabicLetters) >= 0)
                {
                    // No Monitor.Log here: this runs per hover frame and the
                    // interpolated Trace string was allocated every time.
                    shaped = true;
                    break;
                }
            }

            // Draw Arabic hover text in the DGForsha pixel font instead of the
            // monospace Unifont, so item names and descriptions match the
            // dialogue style. Only the font argument of this one draw call is
            // swapped (and only the game's own UI fonts); the swap is scoped
            // to Arabic hover text and needs no restore.
            if (shaped && Instance.tooltipFont != null)
            {
                try
                {
                    for (int i = 0; i < __args.Length; i++)
                    {
                        if (__args[i] is SpriteFont font
                            && (font == Game1.smallFont || font == Game1.dialogueFont
                                || font == Game1.tinyFont || font == Game1.tinyFontBorder))
                            __args[i] = Instance.tooltipFont;
                    }
                }
                catch (Exception ex)
                {
                    Instance.Monitor.Log($"Tooltip font swap skipped: {ex.Message}", LogLevel.Trace);
                }
            }
        }

        private static bool ShapeArabicSpriteBatchText(ref string text)
        {
            if (grandpaStoryDrawActive)
                return true;
            if (Instance == null || !Instance.arabicEnabled || String.IsNullOrEmpty(text))
                return true;

            if (text.IndexOfAny(ArabicText.ArabicLetters) >= 0)
                text = ArabicText.Shape(text);
            return true;
        }

        private static bool ShapeArabicSpriteBatchStringBuilder(ref StringBuilder text)
        {
            if (grandpaStoryDrawActive)
                return true;
            if (Instance == null || !Instance.arabicEnabled || text == null || text.Length == 0)
                return true;
            // Cheap scan first: ToString() allocated a copy of every hover
            // body on every frame, Arabic or not.
            bool hasArabic = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '\u0600' && c <= '\u06ff') { hasArabic = true; break; }
            }
            if (!hasArabic)
                return true;
            string value = text.ToString();
            if (value.IndexOfAny(ArabicText.ArabicLetters) >= 0)
            {
                string shaped = ArabicText.Shape(value);
                if (!String.Equals(shaped, value, StringComparison.Ordinal))
                {
                    text.Clear();
                    text.Append(shaped);
                }
            }
            return true;
        }

        private static void ShapeArabicSpriteTextArgs(object[] __args)
        {
            if (Instance == null || !Instance.arabicEnabled || __args == null)
                return;

            for (int i = 0; i < __args.Length; i++)
            {
                if (!(__args[i] is string value) || String.IsNullOrEmpty(value))
                    continue;

                value = TranslateRuntimeText(value);
                __args[i] = value;

                if (value.IndexOfAny(ArabicText.ArabicLetters) >= 0)
                    __args[i] = ArabicText.Shape(value);
                return;
            }
        }


        private static void BeforeDrawSocialNpcSlot(SocialPage __instance, int i)
        {
            if (Instance == null || !Instance.arabicEnabled || !Instance.translations.TryGetValue("Strings/NPCNames", out Dictionary<string, string> npcTranslations))
                return;

            try
            {
                var names = CachedField(typeof(SocialPage), "names").GetValue(__instance) as System.Collections.IList;
                var displayNames = CachedField(typeof(SocialPage), "npcNames").GetValue(__instance) as Dictionary<string, string>;
                if (names == null || displayNames == null || i < 0 || i >= names.Count)
                    return;

                string characterName = names[i] as string;
                if (!String.IsNullOrEmpty(characterName)
                    && displayNames.ContainsKey(characterName)
                    && npcTranslations.TryGetValue(characterName, out string translatedName))
                {
                    displayNames[characterName] = translatedName;
                }
            }
            catch (Exception ex)
            {
                Instance.Monitor.Log($"Couldn't apply SocialPage display-name translation: {ex.Message}", LogLevel.Trace);
            }
        }

        // Wrapped+shaped dialogue lines, cached by (width, logical text).
        // DrawWrappedArabic runs every frame a dialogue/letter is open;
        // re-wrapping and re-shaping the same text each frame (with a
        // Shape() call per word on a growing candidate line) was a major
        // frame cost. Typewriter prefixes are one-off entries; the cache
        // is capped and cleared wholesale when full.
        private static readonly Dictionary<string, string[]> WrapCache =
            new Dictionary<string, string[]>(StringComparer.Ordinal);
        private const int WrapCacheLimit = 256;

        private static void DrawWrappedArabic(
            SpriteBatch b,
            string logicalText,
            int x,
            int y,
            int width,
            int height,
            float layerDepth,
            Color color
        )
        {
            if (Instance == null || Instance.arabicPixelFontTexture == null ||
                Instance.dialogueGlyphs.Count == 0 || String.IsNullOrEmpty(logicalText))
                return;

            const float scale = 1.12f;
            int lineHeight = Math.Max(1, (int)Math.Ceiling(Instance.dialogueFontLineHeight * scale));
            // width <= 0 means the caller did not give a box (e.g. a speech
            // bubble drawn through SpriteText.drawString): wrap at a wide
            // limit, then right-align within the widest line itself so the
            // text starts at x instead of ~900px to the right of it (the
            // old behaviour, which pushed such text off the bubble/screen).
            bool autoWidth = width <= 0;
            if (autoWidth) width = 900;

            string cacheKey = width + "\n" + logicalText;
            string[] shapedLines;
            if (!WrapCache.TryGetValue(cacheKey, out shapedLines))
            {
                shapedLines = WrapAndShapeArabic(logicalText, width, scale);
                if (WrapCache.Count >= WrapCacheLimit)
                    WrapCache.Clear();
                WrapCache[cacheKey] = shapedLines;
            }

            int boxWidth = width;
            if (autoWidth)
            {
                float widest = 0f;
                foreach (string shaped in shapedLines)
                    widest = Math.Max(widest, MeasureDgForsha(shaped, scale));
                boxWidth = (int)Math.Ceiling(widest);
            }

            int maxLines = height > 0 ? Math.Max(1, height / lineHeight) : Int32.MaxValue;
            int drawCount = Math.Min(shapedLines.Length, maxLines);
            for (int i = 0; i < drawCount; i++)
            {
                string visual = shapedLines[i];
                float lineWidth = MeasureDgForsha(visual, scale);
                float cursorX = x + Math.Max(0f, boxWidth - lineWidth);
                float lineY = y + i * lineHeight;

                foreach (char ch in visual)
                {
                    DialogueGlyph glyph;
                    if (!Instance.dialogueGlyphs.TryGetValue(ch, out glyph))
                    {
                        // Unsupported glyphs still consume a normal space so
                        // neighboring letters don't collapse into each other.
                        cursorX += 8f * scale;
                        continue;
                    }

                    if (glyph.Source.Width > 0 && glyph.Source.Height > 0)
                    {
                        Vector2 position = new Vector2(
                            cursorX + glyph.XOffset * scale,
                            lineY + glyph.YOffset * scale);
                        b.Draw(Instance.arabicPixelFontTexture, position, glyph.Source,
                            color, 0f, Vector2.Zero, scale, SpriteEffects.None, layerDepth);
                    }
                    cursorX += glyph.XAdvance * scale;
                }
            }
        }

        private static string[] WrapAndShapeArabic(string logicalText, int width, float scale)
        {
            // Preserve Stardew's ^ line-break token, then wrap using the real
            // Dg Forsha glyph advances rather than SpriteFont.MeasureString.
            string[] paragraphs = logicalText.Replace("^", "\n")
                .Replace("\r\n", "\n").Replace('\r', '\n')
                .Split(new[] { '\n' }, StringSplitOptions.None);
            List<string> lines = new List<string>();
            float spaceWidth = MeasureDgForsha(" ", scale);

            foreach (string paragraph in paragraphs)
            {
                string[] words = paragraph.Replace('\t', ' ').Split(
                    new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string line = String.Empty;
                float lineWidth = 0f;
                foreach (string word in words)
                {
                    // Measure each word once (Shape is cached) and add widths
                    // incrementally. The old code re-shaped the whole growing
                    // candidate line for every word: O(words^2) shaping.
                    // Lam-alef ligatures can make the true line a few pixels
                    // narrower than the sum, which only wraps marginally
                    // earlier; it never overflows the box.
                    float wordWidth = MeasureDgForsha(ArabicText.Shape(word), scale);
                    float candidateWidth = line.Length == 0 ? wordWidth : lineWidth + spaceWidth + wordWidth;
                    if (line.Length > 0 && candidateWidth > width)
                    {
                        lines.Add(line);
                        line = word;
                        lineWidth = wordWidth;
                    }
                    else
                    {
                        line = line.Length == 0 ? word : line + " " + word;
                        lineWidth = candidateWidth;
                    }

                    if (lineWidth > width)
                    {
                        // Keep a long unbroken token intact where possible; split
                        // it at character boundaries only when it exceeds the box.
                        string chunk = String.Empty;
                        float chunkWidth = 0f;
                        foreach (char ch in line)
                        {
                            float charWidth = MeasureDgForsha(ArabicText.Shape(ch.ToString()), scale);
                            if (chunk.Length > 0 && chunkWidth + charWidth > width)
                            {
                                lines.Add(chunk);
                                chunk = ch.ToString();
                                chunkWidth = charWidth;
                            }
                            else
                            {
                                chunk += ch;
                                chunkWidth += charWidth;
                            }
                        }
                        line = chunk;
                        lineWidth = chunkWidth;
                    }
                }
                if (line.Length > 0 || words.Length == 0) lines.Add(line);
            }

            string[] shaped = new string[lines.Count];
            for (int i = 0; i < lines.Count; i++)
                shaped[i] = ArabicText.Shape(lines[i]);
            return shaped;
        }

        private static float MeasureDgForsha(string text, float scale)
        {
            if (Instance == null || String.IsNullOrEmpty(text)) return 0f;
            float width = 0f;
            foreach (char ch in text)
            {
                DialogueGlyph glyph;
                width += (Instance.dialogueGlyphs.TryGetValue(ch, out glyph) ? glyph.XAdvance : 8) * scale;
            }
            return width;
        }

        private void LoadTranslations(string modDirectory)
        {
            string assetsPath = Path.Combine(modDirectory, "assets");
            if (!Directory.Exists(assetsPath))
                return;

            foreach (string path in Directory.GetFiles(assetsPath, "*.json", SearchOption.AllDirectories))
            {
                string relative = path.Substring(assetsPath.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                string assetName = relative.Substring(0, relative.Length - ".json".Length);

                if (assetName.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
                {
                    // All translated Data assets are loaded by shape. Numeric-key
                    // dictionaries (Boots, hats, Fish, SecretNotes, Achievements,
                    // Quests) are kept separate from string-key dictionaries.
                    // Assets with slash-delimited records are merged field-by-field
                    // below so IDs, prices, ingredients, and flags are never changed.
                    this.translationFiles[assetName] = "assets/" + relative;
                    JObject root = null;
                    try { root = JObject.Parse(File.ReadAllText(path)); }
                    catch (Exception ex)
                    {
                        this.Monitor.Log($"Couldn't inspect data file {path}: {ex.Message}", LogLevel.Error);
                        continue;
                    }

                    // Some Data files mix numeric and string keys (Data/Furniture
                    // has 347 numeric IDs and 298 1.6-style string keys; hats,
                    // Fish and AquariumFish mix a few string keys in). The old
                    // all-or-nothing test loaded the whole file as a string
                    // dictionary, and the generic editor then crashed on 1.5.6
                    // where the game asset is Dictionary<int,string>
                    // (InvalidCastException on Data/Furniture in the SMAPI log).
                    // Split the keys: numeric keys go to the numeric editor,
                    // string keys go to the string editor.
                    bool tvStringTable = assetName.Equals("Data/TV/CookingChannel", StringComparison.OrdinalIgnoreCase)
                        || assetName.Equals("Data/TV/TipChannel", StringComparison.OrdinalIgnoreCase);
                    var numericData = new Dictionary<int, string>();
                    var stringData = new Dictionary<string, string>();
                    foreach (JProperty property in root.Properties())
                    {
                        string value;
                        try { value = property.Value.Value<string>(); }
                        catch { continue; }
                        if (value == null)
                            continue;
                        int keyNumber;
                        if (!tvStringTable && Int32.TryParse(property.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out keyNumber))
                            numericData[keyNumber] = value;
                        else
                            stringData[property.Name] = value;
                    }
                    if (numericData.Count > 0)
                        this.numericTranslations[assetName] = numericData;
                    if (stringData.Count > 0)
                        this.translations[assetName] = stringData;
                    continue;
                }

                if (!assetName.StartsWith("Strings/", StringComparison.OrdinalIgnoreCase)
                    && !assetName.StartsWith("Characters/Dialogue/", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (assetName.Equals("Strings/credits", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        this.creditsLines = JToken.Parse(File.ReadAllText(path))
                            .ToObject<List<string>>();
                    }
                    catch (Exception ex)
                    {
                        this.Monitor.Log($"Couldn't read credits {path}: {ex.Message}", LogLevel.Error);
                    }
                    continue;
                }

                this.translationFiles[assetName] = "assets/" + relative;
                this.LoadDictionary(path, assetName);
            }
        }

        private void LoadNumericDictionary(string path, string assetName)
        {
            try
            {
                var data = JToken.Parse(File.ReadAllText(path))
                    .ToObject<Dictionary<int, string>>();
                if (data == null)
                    return;

                // Do not strip (O), (BC), item IDs, map targets, or quest flags.
                // These are game control tokens, not display text.
                this.numericTranslations[assetName] = data;
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Couldn't read numeric data {path}: {ex.Message}", LogLevel.Error);
            }
        }

        private void LoadTextureIndex(string modDirectory)
        {
            string assetsPath = Path.Combine(modDirectory, "assets");
            if (!Directory.Exists(assetsPath))
                return;

            foreach (string path in Directory.GetFiles(assetsPath, "*.png", SearchOption.AllDirectories))
            {
                string relative = path.Substring(assetsPath.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                string assetName = relative.Substring(0, relative.Length - ".png".Length);
                if (!assetName.Equals("Button", StringComparison.OrdinalIgnoreCase))
                    this.textureAssets[assetName] = "assets/" + relative;
            }
        }

        private void LoadDictionary(string path, string assetName)
        {
            try
            {
                JToken token = JToken.Parse(File.ReadAllText(path));
                if (token.Type != JTokenType.Object)
                    return;

                var data = token.ToObject<Dictionary<string, string>>();
                if (data != null)
                    this.translations[assetName] = data;
            }
            catch (Exception ex)
            {
                this.Monitor.Log($"Couldn't read {path}: {ex.Message}", LogLevel.Error);
            }
        }

        private void OnAssetRequested(object sender, AssetRequestedEventArgs e)
        {
            if (!this.arabicEnabled)
                return;

            if (e.NameWithoutLocale.IsEquivalentTo("Fonts/SmallFont"))
            {
                e.LoadFromModFile<SpriteFont>("assets/Fonts/SmallFont-UnifontExMono-26pxMadeInEn.xnb", AssetLoadPriority.Exclusive);
                return;
            }

            if (e.NameWithoutLocale.IsEquivalentTo("Fonts/SpriteFont1"))
            {
                e.LoadFromModFile<SpriteFont>("assets/Fonts/SpriteFont1-UnifontExMono-36pxMadeInEn.xnb", AssetLoadPriority.Exclusive);
                return;
            }

            // Direct dictionary lookups by normalized asset name. The old
            // code looped every texture (~40), then every translation asset
            // (~150), then every numeric asset, calling IsEquivalentTo on
            // each, for EVERY asset the game requested (location loads
            // request hundreds). Asset names are normalized to forward
            // slashes by SMAPI; normalize defensively anyway.
            string assetName = e.NameWithoutLocale.Name.Replace('\\', '/');
            if (assetName.Equals("Strings/credits", StringComparison.OrdinalIgnoreCase)
                && this.creditsLines != null)
            {
                List<string> lines = this.creditsLines;
                e.Edit(asset =>
                {
                    List<string> data = asset.GetData<List<string>>();
                    for (int i = 0; i < data.Count && i < lines.Count; i++)
                    {
                        if (!String.IsNullOrEmpty(lines[i]))
                            data[i] = lines[i];
                    }
                });
                return;
            }
            string texturePath;
            if (this.textureAssets.TryGetValue(assetName, out texturePath))
            {
                e.LoadFromModFile<Texture2D>(texturePath, AssetLoadPriority.Exclusive);
                return;
            }

            if (e.NameWithoutLocale.IsEquivalentTo("Data/BigCraftablesInformation")
                && this.translations.TryGetValue("Strings/BigCraftables", out Dictionary<string, string> bigCraftableTranslations))
            {
                e.Edit(asset =>
                {
                    var data = asset.AsDictionary<int, string>().Data;
                    int translatedNames = 0;
                    int translatedDescriptions = 0;
                    foreach (var item in data.ToArray())
                    {
                        if (String.IsNullOrEmpty(item.Value))
                            continue;

                        string[] fields = item.Value.Split('/');
                        // Stardew Valley 1.5.6 BigCraftablesInformation layout:
                        // [0]=item name, [1]=price, [2]=edibility, [3]=type,
                        // [4]=description, [5+]=placement/behavior flags.
                        // Unlike 1.6, there is no separate English DisplayName field.
                        if (fields.Length < 5)
                            continue;

                        string lookupName = fields[0].Trim();
                        string name = FindObjectTranslation(bigCraftableTranslations, lookupName, "Name");
                        string description = FindObjectTranslation(bigCraftableTranslations, lookupName, "Description");
                        if (!String.IsNullOrEmpty(name))
                        {
                            fields[0] = name;
                            translatedNames++;
                        }
                        if (!String.IsNullOrEmpty(description))
                        {
                            fields[4] = description;
                            translatedDescriptions++;
                        }
                        data[item.Key] = String.Join("/", fields);
                    }
                    this.Monitor.Log($"BigCraftablesInformation translation pass: {translatedNames} names and {translatedDescriptions} descriptions.", LogLevel.Info);
                });
                return;
            }

            if (e.NameWithoutLocale.IsEquivalentTo("Data/ObjectInformation")
                && this.translations.TryGetValue("Strings/Objects", out Dictionary<string, string> objectTranslations))
            {
                e.Edit(asset =>
                {
                    var data = asset.AsDictionary<int, string>().Data;
                    int translatedNames = 0;
                    int translatedDescriptions = 0;
                    foreach (var item in data.ToArray())
                    {
                        if (String.IsNullOrEmpty(item.Value))
                            continue;

                        string[] fields = item.Value.Split('/');

                        // Stardew Valley 1.5.6 (pre-1.6) ObjectInformation layout:
                        // [0]=internal name, [1]=price, [2]=edibility, [3]=type/category,
                        // [4]=display name, [5]=description.
                        // Do NOT write the translated display name into [0]: the game
                        // uses that field as the object's internal name.
                        // Version 1.6 changed this asset to Data/Objects with named fields.
                        if (fields.Length < 6)
                            continue;

                        string lookupName = fields[4].Trim();
                        string name = FindObjectTranslation(objectTranslations, lookupName, "Name");
                        string description = FindObjectTranslation(objectTranslations, lookupName, "Description");

                        if (!String.IsNullOrEmpty(name))
                        {
                            fields[4] = name;
                            translatedNames++;
                        }
                        if (!String.IsNullOrEmpty(description))
                        {
                            fields[5] = description;
                            translatedDescriptions++;
                        }
                        data[item.Key] = String.Join("/", fields);
                    }

                    this.Monitor.Log(
                        $"ObjectInformation translation pass: {translatedNames} names and {translatedDescriptions} descriptions matched out of {data.Count} records.",
                        LogLevel.Info
                    );
                });
                return;
            }

            if (e.NameWithoutLocale.IsEquivalentTo("Data/Bundles")
                && this.translations.TryGetValue("Data/Bundles", out Dictionary<string, string> bundleTranslations))
            {
                e.Edit(asset =>
                {
                    var data = asset.AsDictionary<string, string>().Data;
                    int applied = 0;
                    // The translation pack is authored against 1.6 bundle data:
                    // key "<Room>/<index>", value
                    // "name/reward/items/colour/itemsNeeded/(unused)/displayName".
                    // On 1.6, translate BOTH name fields (0 and 6) and preserve
                    // reward/items/colour exactly.
                    // On 1.5.6 the layout is different: the bundle name lives in
                    // the KEY ("<Room>/<index> <name>") and value field 0 is the
                    // REWARD ("BO 13 1"). The old code overwrote that reward
                    // with the Arabic name, corrupting the bundle reward.
                    // There, rename the key instead and leave the value alone.
                    var renames = new List<KeyValuePair<string, string>>();
                    foreach (var translation in bundleTranslations)
                    {
                        if (String.IsNullOrWhiteSpace(translation.Value))
                            continue;
                        string[] translatedFields = translation.Value.Split('/');
                        string displayName = translatedFields[translatedFields.Length - 1];
                        if (String.IsNullOrWhiteSpace(displayName))
                            displayName = translatedFields[0];
                        if (String.IsNullOrWhiteSpace(displayName))
                            continue;

                        if (data.TryGetValue(translation.Key, out string original16)
                            && original16.Split('/').Length >= 7 && translatedFields.Length >= 7)
                        {
                            string[] sourceFields = original16.Split('/');
                            sourceFields[0] = displayName;
                            sourceFields[6] = displayName;
                            data[translation.Key] = String.Join("/", sourceFields);
                            applied++;
                            continue;
                        }

                        // 1.5.6 key form: "<Room>/<index> <English name>".
                        foreach (var entry in data.ToArray())
                        {
                            string key = entry.Key;
                            int slash = key.IndexOf('/');
                            if (slash < 0)
                                continue;
                            string prefix = key.Substring(0, slash + 1);
                            if (!translation.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                continue;
                            string rest = key.Substring(slash + 1);
                            int space = rest.IndexOf(' ');
                            if (space < 0)
                                continue;
                            if (!rest.Substring(0, space).Equals(
                                    translation.Key.Substring(slash + 1), StringComparison.OrdinalIgnoreCase))
                                continue;
                            renames.Add(new KeyValuePair<string, string>(key, prefix + rest.Substring(0, space + 1) + displayName));
                            applied++;
                        }
                    }
                    foreach (var rename in renames)
                    {
                        if (data.TryGetValue(rename.Key, out string value) && !data.ContainsKey(rename.Value))
                        {
                            data.Remove(rename.Key);
                            data[rename.Value] = value;
                        }
                    }
                    this.Monitor.Log($"Bundle labels translated: {applied}.", LogLevel.Info);
                });
                return;
            }

            if (e.NameWithoutLocale.IsEquivalentTo("Data/NPCGiftTastes")
                && this.translations.TryGetValue("Data/NPCGiftTastes", out Dictionary<string, string> giftTranslations))
            {
                e.Edit(asset =>
                {
                    var data = asset.AsDictionary<string, string>().Data;
                    int applied = 0;
                    foreach (var translation in giftTranslations)
                    {
                        if (!data.TryGetValue(translation.Key, out string original))
                            continue;
                        string[] sourceFields = original.Split('/');
                        string[] translatedFields = translation.Value.Split('/');
                        // Gift-taste records alternate Arabic reaction / item-ID
                        // lists. Copy only the reaction fields that exist in
                        // BOTH records; never drop a record (and its reactions)
                        // just because a game build added a field.
                        int shared = Math.Min(sourceFields.Length, translatedFields.Length);
                        for (int i = 0; i < shared; i += 2)
                        {
                            if (!String.IsNullOrWhiteSpace(translatedFields[i]))
                                sourceFields[i] = translatedFields[i];
                        }
                        data[translation.Key] = String.Join("/", sourceFields);
                        applied++;
                    }
                    this.Monitor.Log($"NPC gift reaction text translated: {applied} records.", LogLevel.Info);
                });
                return;
            }

            if (e.NameWithoutLocale.IsEquivalentTo("Data/Monsters")
                && this.translations.TryGetValue("Data/Monsters", out Dictionary<string, string> monsterTranslations))
            {
                e.Edit(asset =>
                {
                    var data = asset.AsDictionary<string, string>().Data;
                    int applied = 0;
                    foreach (var translation in monsterTranslations)
                    {
                        if (!data.TryGetValue(translation.Key, out string original))
                            continue;
                        string[] sourceFields = original.Split('/');
                        string[] translatedFields = translation.Value.Split('/');
                        if (sourceFields.Length == 0 || translatedFields.Length == 0)
                            continue;
                        if (!String.IsNullOrWhiteSpace(translatedFields[translatedFields.Length - 1]))
                            sourceFields[sourceFields.Length - 1] = translatedFields[translatedFields.Length - 1];
                        data[translation.Key] = String.Join("/", sourceFields);
                        applied++;
                    }
                    this.Monitor.Log($"Monster display names translated: {applied} records.", LogLevel.Info);
                });
                return;
            }

            Dictionary<string, string> stringTranslations;
            bool hasStringTranslations = this.translations.TryGetValue(assetName, out stringTranslations);
            // Shape-aware registration: mixed Data assets (Data/Furniture,
            // Data/hats, Data/Fish...) carry BOTH numeric (1.5.6) and
            // string (1.6) keys. Registering the string edit on 1.5.6,
            // where the asset is Dictionary<int,string>, only produced
            // the "Skipped editing ... another shape (InvalidCastException)"
            // log noise. Check the game's actual asset type first: string
            // edit only for Dictionary<string,string>, a reflection edit
            // for 1.6 object dictionaries (Dictionary<string,FurnitureData>
            // etc.), and nothing when the numeric edit below is the right
            // shape for this build.
            Type assetDataType = e.DataType;
            bool isStringDictionary = assetDataType == typeof(Dictionary<string, string>);
            bool isNumericDictionary = assetDataType == typeof(Dictionary<int, string>);
            bool isObjectDictionary = assetDataType != null && assetDataType.IsGenericType
                && assetDataType.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                && assetDataType.GetGenericArguments()[0] == typeof(string)
                && assetDataType.GetGenericArguments()[1] != typeof(string);
            if (hasStringTranslations && isObjectDictionary)
            {
                var objectPair = new KeyValuePair<string, Dictionary<string, string>>(assetName, stringTranslations);
                e.Edit(asset => this.ApplyObjectDictionaryTranslations(asset, objectPair));
            }
            if (hasStringTranslations && isStringDictionary)
            {
                var pair = new KeyValuePair<string, Dictionary<string, string>>(assetName, stringTranslations);
                e.Edit(asset =>
                {
                    // The game may store this asset in another shape on some
                    // builds (e.g. Data/Furniture is Dictionary<int,string> on
                    // 1.5.6 and Dictionary<string,FurnitureData> on 1.6). A
                    // failed cast used to crash the mod while editing the
                    // asset; skip the edit instead and keep the game running.
                    IDictionary<string, string> data;
                    try { data = asset.AsDictionary<string, string>().Data; }
                    catch (Exception ex)
                    {
                        this.Monitor.Log($"Skipped editing '{pair.Key}': the game stores it in another shape ({ex.GetType().Name}).", LogLevel.Debug);
                        return;
                    }
                    foreach (var translation in pair.Value)
                    {
                        if (data.ContainsKey(translation.Key))
                        {
                            // Keep commands/placeholders and logical text intact;
                            // SpriteText/SpriteBatch perform the single visual
                            // shaping pass when the value is actually drawn.
                            data[translation.Key] = translation.Value;
                        }
                        else if (pair.Key.Equals("Strings/StringsFromCSFiles", StringComparison.OrdinalIgnoreCase)
                            && IsLegacySocialPageKey(translation.Key))
                        {
                            data[translation.Key] = translation.Value;
                        }
                    }
                });
                // Do NOT return yet: mixed Data assets (e.g. Data/Furniture
                // on 1.5.6) have BOTH string and numeric parts, and the old
                // return meant the numeric part was never applied. The
                // wrong-shape edit above is caught and skipped inside.
            }

            Dictionary<int, string> numericTranslationsForAsset;
            if (isNumericDictionary
                && this.numericTranslations.TryGetValue(assetName, out numericTranslationsForAsset))
            {
                var numericPair = new KeyValuePair<string, Dictionary<int, string>>(assetName, numericTranslationsForAsset);
                e.Edit(asset =>
                {
                    IDictionary<int, string> data;
                    try { data = asset.AsDictionary<int, string>().Data; }
                    catch (Exception ex)
                    {
                        this.Monitor.Log($"Skipped editing '{numericPair.Key}': the game stores it in another shape ({ex.GetType().Name}).", LogLevel.Debug);
                        return;
                    }
                    int appliedQuestTitles = 0;
                    int skippedQuestRecords = 0;
                    foreach (var translation in numericPair.Value)
                    {
                        if (!data.TryGetValue(translation.Key, out string original))
                            continue;

                        if (numericPair.Key.Equals("Data/Quests", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] sourceFields = original.Split('/');
                            string[] translatedFields = translation.Value.Split('/');

                            // Quest data layouts can differ slightly between game
                            // builds and translation packs. Do NOT require equal field
                            // counts: that caused valid Arabic titles to be skipped.
                            // Copy only the four human-readable fields which exist in
                            // BOTH records; preserve every gameplay/control field from
                            // the game's original record.
                            if (sourceFields.Length < 4 || translatedFields.Length < 4)
                            {
                                skippedQuestRecords++;
                                continue;
                            }

                            sourceFields[1] = translatedFields[1]; // visible quest title
                            appliedQuestTitles++;
                            sourceFields[2] = translatedFields[2]; // description
                            sourceFields[3] = translatedFields[3]; // objective

                            // Completion dialogue is optional and only copied when
                            // both layouts contain the field at index 9.
                            if (sourceFields.Length > 9 && translatedFields.Length > 9)
                                sourceFields[9] = translatedFields[9];

                            data[translation.Key] = String.Join("/", sourceFields);
                        }
                        else if (numericPair.Key.Equals("Data/Boots", StringComparison.OrdinalIgnoreCase)
                            || numericPair.Key.Equals("Data/hats", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] sourceFields = original.Split('/');
                            string[] translatedFields = translation.Value.Split('/');
                            // 1.6 added a separate display-name field to these assets.
                            // On 1.5.6 the visible name is field 0 and description is
                            // field 1; copy only those fields, regardless of newer
                            // source field count, and preserve all stats/flags.
                            if (sourceFields.Length >= 2 && translatedFields.Length >= 2)
                            {
                                sourceFields[0] = translatedFields[0];
                                sourceFields[1] = translatedFields[1];
                                data[translation.Key] = String.Join("/", sourceFields);
                                appliedQuestTitles++;
                            }
                        }
                        else if (numericPair.Key.Equals("Data/Fish", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] sourceFields = original.Split('/');
                            string[] translatedFields = translation.Value.Split('/');
                            // In 1.5.6 the fish name is still field 0. Newer packs
                            // may have an extra field, so do not require equal lengths.
                            if (sourceFields.Length > 0 && translatedFields.Length > 0)
                            {
                                sourceFields[0] = translatedFields[0];
                                data[translation.Key] = String.Join("/", sourceFields);
                                appliedQuestTitles++;
                            }
                        }
                        else if (numericPair.Key.Equals("Data/Achievements", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] sourceFields = original.Split('^');
                            string[] translatedFields = translation.Value.Split('^');
                            if (sourceFields.Length >= 2 && translatedFields.Length >= 2)
                            {
                                sourceFields[0] = translatedFields[0];
                                sourceFields[1] = translatedFields[1];
                                data[translation.Key] = String.Join("^", sourceFields);
                                appliedQuestTitles++;
                            }
                        }
                        else if (numericPair.Key.Equals("Data/SecretNotes", StringComparison.OrdinalIgnoreCase))
                        {
                            // Secret notes are narrative strings with embedded game tags.
                            // The translated file preserves those tags and placeholders.
                            data[translation.Key] = translation.Value;
                            appliedQuestTitles++;
                        }
                        else
                        {
                            data[translation.Key] = translation.Value;
                        }
                    }
                    if (numericPair.Key.Equals("Data/Quests", StringComparison.OrdinalIgnoreCase))
                    {
                        this.Monitor.Log($"Quest translation pass: {appliedQuestTitles} titles applied; {skippedQuestRecords} malformed records skipped; {numericPair.Value.Count} translations loaded.", LogLevel.Info);
                    }
                });
                return;
            }
        }

        // 1.6 object-shaped Data assets (Dictionary<string,FurnitureData>,
        // Dictionary<string,HatData>, ...): the translation pack stores
        // slash records, the game stores data objects. Set the human-
        // readable DisplayName/Description properties by reflection,
        // resolving [LocalizedText Strings\Furniture:X] name tokens
        // against the pack's own Strings/Furniture table. Best-effort:
        // any entry/property that doesn't match is left untouched.
        private void ApplyObjectDictionaryTranslations(
            IAssetData asset, KeyValuePair<string, Dictionary<string, string>> pair)
        {
            try
            {
                var data = asset.GetData<System.Collections.IDictionary>();
                if (data == null)
                    return;
                int applied = 0;
                foreach (var translation in pair.Value)
                {
                    if (!data.Contains(translation.Key))
                        continue;
                    object entry = data[translation.Key];
                    if (entry == null)
                        continue;
                    string[] fields = translation.Value.Split('/');
                    string displayName = null;
                    string description = null;
                    foreach (string field in fields)
                    {
                        string trimmed = field.Trim();
                        if (trimmed.StartsWith("[LocalizedText ", StringComparison.OrdinalIgnoreCase)
                            && trimmed.EndsWith("]"))
                        {
                            string token = trimmed.Substring(
                                "[LocalizedText ".Length,
                                trimmed.Length - "[LocalizedText ".Length - 1);
                            int colon = token.LastIndexOf(':');
                            if (colon > 0)
                            {
                                string table = token.Substring(0, colon).Replace('\\', '/');
                                string key = token.Substring(colon + 1);
                                Dictionary<string, string> map;
                                string resolved;
                                if (this.translations.TryGetValue(table, out map)
                                    && map.TryGetValue(key, out resolved))
                                    displayName = resolved;
                            }
                        }
                    }
                    if (displayName == null && fields.Length > 0
                        && fields[0].IndexOfAny(ArabicText.ArabicLetters) >= 0)
                        displayName = fields[0];
                    if (fields.Length > 1
                        && fields[1].IndexOfAny(ArabicText.ArabicLetters) >= 0)
                        description = fields[1];

                    Type entryType = entry.GetType();
                    bool changed = false;
                    if (!String.IsNullOrEmpty(displayName))
                    {
                        PropertyInfo prop = entryType.GetProperty("DisplayName");
                        if (prop != null && prop.CanWrite && prop.PropertyType == typeof(string))
                        {
                            prop.SetValue(entry, displayName, null);
                            changed = true;
                        }
                    }
                    if (!String.IsNullOrEmpty(description))
                    {
                        PropertyInfo prop = entryType.GetProperty("Description");
                        if (prop != null && prop.CanWrite && prop.PropertyType == typeof(string))
                        {
                            prop.SetValue(entry, description, null);
                            changed = true;
                        }
                    }
                    if (changed)
                        applied++;
                }
                this.Monitor.Log(
                    $"Object-shaped edit '{pair.Key}': {applied} records translated.",
                    LogLevel.Debug);
            }
            catch (Exception ex)
            {
                this.Monitor.Log(
                    $"Object-shaped edit '{pair.Key}' skipped safely: {ex.Message}",
                    LogLevel.Debug);
            }
        }

        // Normalized-key index per translation map, built once. The old
        // FindObjectTranslation linearly scanned the whole map (Objects:
        // 1,532 entries) and re-normalized every key with a StringBuilder
        // on EVERY call — and it is called from getDescription /
        // get_DisplayName postfixes, i.e. per tooltip/shop frame.
        private static readonly Dictionary<Dictionary<string, string>, Dictionary<string, string>> NormalizedIndexCache =
            new Dictionary<Dictionary<string, string>, Dictionary<string, string>>();

        private static string FindObjectTranslation(Dictionary<string, string> translations, string objectName, string suffix)
        {
            if (translations == null || String.IsNullOrEmpty(objectName))
                return null;
            string direct = objectName + "_" + suffix;
            if (translations.TryGetValue(direct, out string value))
                return value;

            Dictionary<string, string> index;
            if (!NormalizedIndexCache.TryGetValue(translations, out index))
            {
                index = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in translations)
                {
                    string normalized = NormalizeObjectKey(pair.Key);
                    if (!index.ContainsKey(normalized))
                        index[normalized] = pair.Value;
                }
                NormalizedIndexCache[translations] = index;
            }
            string compact = NormalizeObjectKey(objectName) + NormalizeObjectKey(suffix);
            return index.TryGetValue(compact, out value) ? value : null;
        }

        private static string NormalizeObjectKey(string value)
        {
            if (String.IsNullOrEmpty(value))
                return String.Empty;
            var result = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (Char.IsLetterOrDigit(c))
                    result.Append(Char.ToLowerInvariant(c));
            }
            return result.ToString();
        }

        private static bool IsLegacySocialPageKey(string key)
        {
            return key == "SocialPage.cs.11635" || key == "SocialPage.cs.11636" || key == "SocialPage.cs.11637"
                || key == "SocialPage.cs.11639" || key == "SocialPage.cs.11640"
                || key == "SocialPage.cs.11642" || key == "SocialPage.cs.11643";
        }
    }

    public sealed class ModConfig
    {
        public bool ArabicEnabled { get; set; } = true;
    }

    internal static class ArabicText
    {
        private sealed class Forms
        {
            public readonly string Isolated;
            public readonly string Final;
            public readonly string Initial;
            public readonly string Medial;
            public readonly bool Before;
            public readonly bool After;

            public Forms(string isolated, string final, string initial, string medial, bool before, bool after)
            {
                this.Isolated = isolated;
                this.Final = final;
                this.Initial = initial;
                this.Medial = medial;
                this.Before = before;
                this.After = after;
            }
        }

        private static readonly Dictionary<char, Forms> Map = new Dictionary<char, Forms>
        {
            ['ا'] = new Forms("ﺍ", "ﺎ", null, null, true, false),
            ['ب'] = new Forms("ﺏ", "ﺐ", "ﺑ", "ﺒ", true, true),
            ['ت'] = new Forms("ﺕ", "ﺖ", "ﺗ", "ﺘ", true, true),
            ['ث'] = new Forms("ﺙ", "ﺚ", "ﺛ", "ﺜ", true, true),
            ['ج'] = new Forms("ﺝ", "ﺞ", "ﺟ", "ﺠ", true, true),
            ['ح'] = new Forms("ﺡ", "ﺢ", "ﺣ", "ﺤ", true, true),
            ['خ'] = new Forms("ﺥ", "ﺦ", "ﺧ", "ﺨ", true, true),
            ['د'] = new Forms("ﺩ", "ﺪ", null, null, true, false),
            ['ذ'] = new Forms("ﺫ", "ﺬ", null, null, true, false),
            ['ر'] = new Forms("ﺭ", "ﺮ", null, null, true, false),
            ['ز'] = new Forms("ﺯ", "ﺰ", null, null, true, false),
            ['س'] = new Forms("ﺱ", "ﺲ", "ﺳ", "ﺴ", true, true),
            ['ش'] = new Forms("ﺵ", "ﺶ", "ﺷ", "ﺸ", true, true),
            ['ص'] = new Forms("ﺹ", "ﺺ", "ﺻ", "ﺼ", true, true),
            ['ض'] = new Forms("ﺽ", "ﺾ", "ﺿ", "ﻀ", true, true),
            ['ط'] = new Forms("ﻁ", "ﻂ", "ﻃ", "ﻄ", true, true),
            ['ظ'] = new Forms("ﻅ", "ﻆ", "ﻇ", "ﻈ", true, true),
            ['ع'] = new Forms("ﻉ", "ﻊ", "ﻋ", "ﻌ", true, true),
            ['غ'] = new Forms("ﻍ", "ﻎ", "ﻏ", "ﻐ", true, true),
            ['ف'] = new Forms("ﻑ", "ﻒ", "ﻓ", "ﻔ", true, true),
            ['ق'] = new Forms("ﻕ", "ﻖ", "ﻗ", "ﻘ", true, true),
            ['ك'] = new Forms("ﻙ", "ﻚ", "ﻛ", "ﻜ", true, true),
            ['ل'] = new Forms("ﻝ", "ﻞ", "ﻟ", "ﻠ", true, true),
            ['م'] = new Forms("ﻡ", "ﻢ", "ﻣ", "ﻤ", true, true),
            ['ن'] = new Forms("ﻥ", "ﻦ", "ﻧ", "ﻨ", true, true),
            ['ه'] = new Forms("ﻩ", "ﻪ", "ﻫ", "ﻬ", true, true),
            ['و'] = new Forms("ﻭ", "ﻮ", null, null, true, false),
            ['ي'] = new Forms("ﻱ", "ﻲ", "ﻳ", "ﻴ", true, true),
            ['ى'] = new Forms("ﻯ", "ﻰ", null, null, true, false),
            ['ة'] = new Forms("ﺓ", "ﺔ", null, null, true, false),
            ['ء'] = new Forms("ﺀ", null, null, null, false, false),
            ['ئ'] = new Forms("ﺉ", "ﺊ", "ﺋ", "ﺌ", true, true),
            ['ؤ'] = new Forms("ﺅ", "ﺆ", null, null, true, false),
            ['إ'] = new Forms("ﺇ", "ﺈ", null, null, true, false),
            ['أ'] = new Forms("ﺃ", "ﺄ", null, null, true, false),
            ['آ'] = new Forms("ﺁ", "ﺂ", null, null, true, false),
            // Letters the pack's text occasionally uses. Their glyphs are not
            // in the bundled BMFont atlases (the data was normalised to plain
            // Arabic letters), but the shaper must still join them correctly
            // if a fuller font is ever swapped in.
            ['ٱ'] = new Forms("ﭐ", "ﭑ", null, null, true, false),
            ['پ'] = new Forms("ﭖ", "ﭗ", "ﭘ", "ﭙ", true, true),
            ['چ'] = new Forms("ﭺ", "ﭻ", "ﭼ", "ﭽ", true, true),
            ['گ'] = new Forms("ﮒ", "ﮓ", "ﮔ", "ﮕ", true, true),
            ['ک'] = new Forms("ﮎ", "ﮏ", "ﮐ", "ﮑ", true, true),
            ['ی'] = new Forms("ﯼ", "ﯽ", "ﯾ", "ﯿ", true, true),
            ['ڤ'] = new Forms("ﭪ", "ﭫ", "ﭬ", "ﭭ", true, true),
        };

        public static readonly char[] ArabicLetters = Map.Keys.ToArray();
        // The first alternative protects dialogue commands that carry an
        // argument up to their closing '#': $q 17/18 Sun_old#, $r 17 0 Sun_17#,
        // $c 0.5#, $d cc#. Without it, the word-order reversal below would
        // scramble the argument (e.g. "$q 17/18 Sun_old#" -> "$q Sun_old# 17/18")
        // and the game would no longer recognise the response/condition.
        private static readonly Regex DialogueControlTokens = new Regex(
            @"(\$[qrcd]\s[^#]*#|\#\$[A-Za-z0-9][^\#]*\#|\$[A-Za-z0-9]|\#)", RegexOptions.Compiled);

        // Shaped-string cache. Shape() runs inside Harmony prefixes on
        // SpriteBatch.DrawString / SpriteText.drawString, i.e. for every
        // string the game draws, every frame (HUD, clock, money, names,
        // dialogue). The shaping itself is regex splits + list allocations,
        // so re-shaping the same logical string 60x/second was a major
        // frame cost and GC source on 32-bit phones. The same logical text
        // always shapes to the same visual text, so cache it. The cache is
        // capped and cleared wholesale when full (typewriter dialogue
        // prefixes are the main source of one-off entries); draw calls are
        // on the game's main thread, so no locking is needed.
        private static readonly Dictionary<string, string> ShapeCache =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private const int ShapeCacheLimit = 4096;

        public static string Shape(string input)
        {
            if (String.IsNullOrEmpty(input) || input.IndexOfAny(ArabicLetters) < 0)
                return input;

            string cached;
            if (ShapeCache.TryGetValue(input, out cached))
                return cached;
            string result = ShapeUncached(input);
            if (ShapeCache.Count >= ShapeCacheLimit)
                ShapeCache.Clear();
            ShapeCache[input] = result;
            return result;
        }

        private static string ShapeUncached(string input)
        {

            // '\n' is a real line break in tooltips and other SpriteFont text.
            // Shape each line independently, exactly like '^' below, so the
            // game's wrapping cannot reverse the order of the lines. Without
            // this, a two-sentence tooltip (e.g. the watering can) renders
            // with its lines top-to-bottom reversed.
            if (input.IndexOf('\n') >= 0)
            {
                string[] textLines = input.Split(new[] { '\n' }, StringSplitOptions.None);
                var shapedLines = new StringBuilder(input.Length);
                for (int line = 0; line < textLines.Length; line++)
                {
                    if (line > 0)
                        shapedLines.Append('\n');
                    shapedLines.Append(Shape(textLines[line]));
                }
                return shapedLines.ToString();
            }

            // In Stardew dialogue, ^ is a line-break control token. Keep it
            // exactly where it was and shape each line independently.
            if (input.IndexOf('^') >= 0)
            {
                string[] dialogueLines = input.Split(new[] { '^' }, StringSplitOptions.None);
                var shapedDialogue = new StringBuilder(input.Length);
                for (int line = 0; line < dialogueLines.Length; line++)
                {
                    if (line > 0)
                        shapedDialogue.Append('^');
                    shapedDialogue.Append(Shape(dialogueLines[line]));
                }
                return shapedDialogue.ToString();
            }

            // Preserve Stardew's inline control codes ($s, $h, #$b#, etc.).
            // They are zero-width game instructions, not RTL text. Split them
            // out before bidi shaping so they cannot be moved into a word.
            string[] controlParts = DialogueControlTokens.Split(input);
            if (controlParts.Length > 1)
            {
                var shaped = new StringBuilder(input.Length);
                foreach (string part in controlParts)
                {
                    if (IsDialogueControlToken(part))
                        shaped.Append(part);
                    else
                        shaped.Append(ShapePlainText(part));
                }
                return shaped.ToString();
            }

            return ShapePlainText(input);
        }

        private static bool IsDialogueControlToken(string value)
        {
            return value == "#"
                || (value.Length == 2 && value[0] == '$' && Char.IsLetterOrDigit(value[1]))
                || (value.Length >= 4 && value.StartsWith("#$", StringComparison.Ordinal)
                    && value[value.Length - 1] == '#')
                || (value.Length >= 4 && value[0] == '$'
                    && (value[1] == 'q' || value[1] == 'r' || value[1] == 'c' || value[1] == 'd')
                    && value[2] == ' ' && value[value.Length - 1] == '#');
        }

        private static string ShapePlainText(string input)
        {
            if (String.IsNullOrEmpty(input) || input.IndexOfAny(ArabicLetters) < 0)
                return input;

            var parts = Regex.Split(input, @"(\s+)");
            var output = new StringBuilder(input.Length);
            int i = 0;
            while (i < parts.Length)
            {
                if (String.IsNullOrEmpty(parts[i]))
                {
                    i++;
                    continue;
                }
                if (IsWhitespace(parts[i]))
                {
                    output.Append(parts[i++]);
                    continue;
                }

                var tokens = new List<string>();
                int j = i;
                while (j < parts.Length && !IsWhitespace(parts[j]))
                {
                    tokens.Add(ShapeLogicalToken(parts[j]));
                    j++;
                    if (j < parts.Length && IsWhitespace(parts[j]))
                    {
                        // Handle spacing tokens
                        tokens.Add(parts[j]);
                        j++;
                    }
                }

                // Reverse the order of words/tokens in visual RTL line while keeping individual words correct.
                // A token that is only punctuation (e.g. a lone '(' separated by spaces)
                // must also be mirrored, or it lands on the wrong side of the word.
                // Tokens that contain a letter or digit are left alone: "(O)286" and
                // other gameplay IDs must never be mirrored.
                // Exception: a token that is only digits/punctuation and ends with
                // a closing bracket ("10%)" at the end of an Arabic parenthetical)
                // carries that bracket as the closing bracket of an RTL run, so
                // mirror it too. The token-level shaper cannot see it (no Arabic
                // letters inside), but the line is Arabic and the bracket belongs
                // to the Arabic parenthetical.
                for (int k = 0; k < tokens.Count; k++)
                {
                    string tk = tokens[k];
                    if (String.IsNullOrEmpty(tk) || IsWhitespace(tk))
                        continue;
                    if (!ContainsAnyLetterOrDigit(tk)
                        || Regex.IsMatch(tk, @"^[0-9:.,%]+[)\]}]$"))
                        tokens[k] = MirrorBrackets(tk);
                }
                tokens.Reverse();
                foreach (string t in tokens)
                {
                    output.Append(t);
                }
                i = j;
            }
            return output.ToString();
        }

        private static bool IsWhitespace(string value)
        {
            return !String.IsNullOrEmpty(value) && value.Trim().Length == 0;
        }

        private static bool ContainsArabic(string value)
        {
            return !String.IsNullOrEmpty(value) && value.IndexOfAny(ArabicLetters) >= 0;
        }

        // Mirror bracket glyphs for RTL: logical '(' must display as the
        // ')' glyph on the right side of an Arabic word, and vice versa.
        // The game font has no bidi mirroring, so the shaper must do it.
        private static string MirrorBrackets(string run)
        {
            if (String.IsNullOrEmpty(run))
                return run;
            var mirrored = new StringBuilder(run.Length);
            foreach (char c in run)
            {
                switch (c)
                {
                    case '(': mirrored.Append(')'); break;
                    case ')': mirrored.Append('('); break;
                    case '[': mirrored.Append(']'); break;
                    case ']': mirrored.Append('['); break;
                    case '{': mirrored.Append('}'); break;
                    case '}': mirrored.Append('{'); break;
                    case '«': mirrored.Append('»'); break;
                    case '»': mirrored.Append('«'); break;
                    case '‹': mirrored.Append('›'); break;
                    case '›': mirrored.Append('‹'); break;
                    default: mirrored.Append(c); break;
                }
            }
            return mirrored.ToString();
        }

        private static bool ContainsAnyLetterOrDigit(string value)
        {
            if (String.IsNullOrEmpty(value))
                return false;
            foreach (char c in value)
            {
                if (Char.IsLetterOrDigit(c))
                    return true;
            }
            return false;
        }

        private static string ShapeLogicalToken(string token)
        {
            if (String.IsNullOrEmpty(token) || !ContainsArabic(token))
                return token;

            // Keep paired punctuation around an Arabic token. Reversing the
            // punctuation runs would turn (مغادرة) into )مغادرة( on screen.
            if (token.Length >= 3)
            {
                char first = token[0];
                char last = token[token.Length - 1];
                bool paired = (first == '(' && last == ')')
                    || (first == '[' && last == ']')
                    || (first == '{' && last == '}')
                    || (first == '（' && last == '）');
                if (paired && ContainsArabic(token.Substring(1, token.Length - 2)))
                    return first + ShapeLogicalToken(token.Substring(1, token.Length - 2)) + last;
            }

            // Split mixed-direction words into script runs. Arabic runs are
            // reshaped and reversed by ShapeArabicRunWithLigatures. For an
            // Arabic-leading token, reverse the run order too, so punctuation
            // and embedded Latin/digit runs land on the correct visual side
            // instead of being stranded after the Arabic word.
            var runs = new List<string>();
            int start = 0;
            while (start < token.Length)
            {
                bool arabic = IsArabicRunChar(token[start]);
                int end = start + 1;
                while (end < token.Length && IsArabicRunChar(token[end]) == arabic)
                    end++;

                string run = token.Substring(start, end - start);
                runs.Add(arabic ? ShapeArabicRunWithLigatures(run) : run);
                start = end;
            }

            int firstStrong = token.Length == 0 ? -1 : 0;
            while (firstStrong >= 0 && firstStrong < token.Length &&
                !Map.ContainsKey(token[firstStrong]) && !Char.IsLetterOrDigit(token[firstStrong]))
                firstStrong++;

            // A token that starts with a digit ("8:00م)") has no Arabic first
            // strong character, so the run reversal below never ran and its
            // closing bracket stayed unmirrored: the locked-door line showed
            // "(يفتح من 9:00ص إلى 8:00م)" with ')' on both ends. A token that
            // ends with a closing bracket and contains Arabic is the tail of
            // an RTL run, so mirror and reverse it too. Tokens without Arabic
            // ("(O)286", gameplay IDs) are untouched: ShapeLogicalToken
            // already returned them unchanged above.
            bool arabicLeading = firstStrong >= 0 && firstStrong < token.Length && Map.ContainsKey(token[firstStrong]);
            bool endsWithClosingBracket = token.Length > 0
                && (token[token.Length - 1] == ')' || token[token.Length - 1] == ']'
                    || token[token.Length - 1] == '}' || token[token.Length - 1] == '）');
            if (arabicLeading || (endsWithClosingBracket && ContainsArabic(token)))
            {
                // Reversing the run order also reverses the position of any
                // brackets, so mirror them too. Before this fix, a token like
                // "الأبيض(فجل)." rendered with its brackets flipped on screen:
                // the paired "(...)" shortcut above only saved tokens that were
                // exactly "(...)" with nothing else attached.
                for (int r = 0; r < runs.Count; r++)
                    runs[r] = MirrorBrackets(runs[r]);
                runs.Reverse();
            }

            return String.Concat(runs);
        }

        private static bool IsArabicRunChar(char c)
        {
            return Map.ContainsKey(c) || IsArabicMark(c);
        }

        private static bool IsArabicMark(char c)
        {
            return (c >= '\u064b' && c <= '\u065f') || c == '\u0670' || c == '\u06d6'
                || (c >= '\u06d7' && c <= '\u06ed');
        }

        private static string ShapeArabicRunWithLigatures(string run)
        {
            // Shape lam-alef ligatures wherever they occur in a word, not only
            // when the entire word consists of "لا". The font contains the
            // Unicode presentation-form glyphs used below.
            return ShapeArabicRun(run);
        }

        private static string ShapeArabicRun(string logical)
        {
            var visual = new List<string>(logical.Length);
            for (int i = 0; i < logical.Length;)
            {
                if (!Map.ContainsKey(logical[i]))
                {
                    visual.Add(logical[i].ToString());
                    i++;
                    continue;
                }

                Forms current = Map[logical[i]];
                int previousIndex = i - 1;
                while (previousIndex >= 0 && IsArabicMark(logical[previousIndex]))
                    previousIndex--;

                // Lam followed directly by one of the four alef variants is a
                // single visual glyph. Select its isolated/final form according
                // to whether the preceding Arabic letter joins to lam.
                if (logical[i] == 'ل' && i + 1 < logical.Length)
                {
                    char alef = logical[i + 1];
                    string isolated = alef == 'ا' ? "ﻻ"
                        : alef == 'أ' ? "ﻷ"
                        : alef == 'إ' ? "ﻹ"
                        : alef == 'آ' ? "ﻵ" : null;
                    string final = alef == 'ا' ? "ﻼ"
                        : alef == 'أ' ? "ﻸ"
                        : alef == 'إ' ? "ﻺ"
                        : alef == 'آ' ? "ﻶ" : null;
                    if (isolated != null)
                    {
                        bool joinsPrevious = previousIndex >= 0
                            && Map.ContainsKey(logical[previousIndex])
                            && Map[logical[previousIndex]].After
                            && current.Before;
                        visual.Add(joinsPrevious ? final : isolated);
                        i += 2;
                        continue;
                    }
                }

                int nextIndex = i + 1;
                while (nextIndex < logical.Length && IsArabicMark(logical[nextIndex]))
                    nextIndex++;

                bool previous = previousIndex >= 0 && Map.ContainsKey(logical[previousIndex])
                    && Map[logical[previousIndex]].After && current.Before;
                bool next = nextIndex < logical.Length && Map.ContainsKey(logical[nextIndex])
                    && current.After && Map[logical[nextIndex]].Before;

                string form = previous && next ? current.Medial : previous ? current.Final : next ? current.Initial : current.Isolated;
                var cluster = new StringBuilder(form);
                i++;
                while (i < logical.Length && IsArabicMark(logical[i]))
                    cluster.Append(logical[i++]);
                visual.Add(cluster.ToString());
            }
            visual.Reverse();
            return String.Concat(visual);
        }
    }
}
