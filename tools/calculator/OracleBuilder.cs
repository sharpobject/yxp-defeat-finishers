using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class Program
{
    private const string OutputMarker = ".game-oracle-output";

    private static int Main(string[] args)
    {
        try
        {
            var options = Options.Parse(args);
            var policy = JsonSerializer.Deserialize<StripPolicy>(
                File.ReadAllText(options.PolicyPath), JsonOptions())
                ?? throw new InvalidOperationException("The strip policy is empty.");
            Generate(options, policy);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"game-oracle-builder: {exception.Message}");
            return 2;
        }
    }

    private static void Generate(Options options, StripPolicy policy)
    {
        var sourceRoot = Path.GetFullPath(options.SourceRoot);
        var outputRoot = Path.GetFullPath(options.OutputRoot);
        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"Decompiled source root not found: {sourceRoot}");
        }

        var allFiles = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var relativeToFull = allFiles.ToDictionary(
            path => Normalize(Path.GetRelativePath(sourceRoot, path)),
            path => path,
            StringComparer.Ordinal);

        var preparationActions = ExtractPreparationBattleActions(relativeToFull);
        var selected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var relative in policy.CoreFiles.Concat(policy.AlwaysInclude))
        {
            Require(relativeToFull, relative);
            selected.Add(Normalize(relative));
        }
        // Newer clients call these hooks even in ranked battles. Keep their
        // source-derived checks; ranked players have no Xian Mo strategies.
        if (relativeToFull.ContainsKey("XianMoStrategyFunctions.cs"))
            selected.Add("XianMoStrategyFunctions.cs");
        foreach (string currentCombatType in new[] { "CardExecutionContext.cs", "BattleBuffManager.cs", "TemporaryCardFaceSnapshot.cs", "ShiGuFunctions.cs", "BattleCardClassification.cs", "ZhaoShiAffixFunctions.cs", "FaZeFunctions.cs" })
        {
            Require(relativeToFull, currentCombatType);
            selected.Add(currentCombatType);
        }
        var missingCardSources = new List<int>();
        foreach (var cardId in options.CardIds)
        {
            var relative = $"Card_{cardId}.cs";
            if (relativeToFull.ContainsKey(relative)) selected.Add(relative);
            else missingCardSources.Add(cardId);
        }
        if (options.AllCards)
        {
            foreach (var relative in relativeToFull.Keys.Where(path =>
                System.Text.RegularExpressions.Regex.IsMatch(
                    path, @"^Card_[0-9]+\.cs$",
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
            {
                selected.Add(relative);
            }
        }

        // CardItem.RefreshSpecialCard contains the version-specific dispatch for cards
        // whose battle config is rewritten from talents or season state. Retain only
        // its stateful UpdateCardInfo branch and include every Card_N helper it names.
        var refreshSpecialCardBody = ExtractRefreshSpecialCardBody(relativeToFull);
        var cardReference = new System.Text.RegularExpressions.Regex(@"\bCard_([0-9]+)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        foreach (System.Text.RegularExpressions.Match match in cardReference.Matches(refreshSpecialCardBody))
        {
            var dependency = $"Card_{match.Groups[1].Value}.cs";
            if (relativeToFull.ContainsKey(dependency)) selected.Add(dependency);
        }

        // Card implementations occasionally call another Card_N helper directly. Follow
        // those references to a fixed point so replay-specific slices stay complete.
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var relative in selected.ToArray())
            {
                // Preparation actions have their own cached action object and an
                // inherited empty battle body. Their UI dependencies never run here.
                if (preparationActions.ContainsKey(relative)) continue;
                var sourceText = File.ReadAllText(relativeToFull[relative]);
                foreach (System.Text.RegularExpressions.Match match in cardReference.Matches(sourceText))
                {
                    var dependency = $"Card_{match.Groups[1].Value}.cs";
                    if (relativeToFull.ContainsKey(dependency) && selected.Add(dependency)) changed = true;
                }
                var root = CSharpSyntaxTree.ParseText(sourceText).GetCompilationUnitRoot();
                foreach (var baseType in root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .SelectMany(classNode => classNode.BaseList?.Types ?? []))
                {
                    var typeName = baseType.Type switch
                    {
                        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                        GenericNameSyntax generic => generic.Identifier.ValueText,
                        _ => null
                    };
                    if (typeName is null) continue;
                    if (typeName == "ILRComponentBase") continue;
                    var dependency = $"{typeName}.cs";
                    if (relativeToFull.ContainsKey(dependency) && selected.Add(dependency)) changed = true;
                }
            }
        }

        // Proto messages are generated data-only code. Selecting the whole Proto directory
        // avoids a brittle hand-maintained graph and remains small compared with UI sources.
        foreach (var relative in relativeToFull.Keys.Where(path => path.StartsWith("Proto/", StringComparison.Ordinal)))
        {
            selected.Add(relative);
        }

        if (options.InputManifest is not null)
        {
            // CardItem supplies the stateful dispatch extracted for the runtime scaffold.
            var inputs = selected.Append("CardItem.cs").Concat(selected.Where(preparationActions.ContainsKey).Select(path => preparationActions[path].BaseFile)).Distinct().OrderBy(value => value).ToArray();
            File.WriteAllText(options.InputManifest,
                JsonSerializer.Serialize(inputs, JsonOptions(writeIndented: true)) + Environment.NewLine);
            Console.WriteLine($"Selected {inputs.Length} input files; manifest: {options.InputManifest}");
            return;
        }

        PrepareOutput(outputRoot);
        var generatedSourceRoot = Path.Combine(outputRoot, "src");
        Directory.CreateDirectory(generatedSourceRoot);

        var choiceRegistry = JsonSerializer.Deserialize<Dictionary<string, SeededChoicesRewriter.FileSites>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "seeded_rng_sites.json")), JsonOptions())!;
        // Older dumps must still compile and replay normally even if they lack
        // types referenced by the current seeded policy. Do not inject that
        // policy at all unless every getter-bearing source file was reviewed.
        bool seededPolicySupported = options.AllCards && selected.All(relative =>
        {
            var source = preparationActions.TryGetValue(relative, out var preparation) ? preparation.BattleSource : File.ReadAllText(relativeToFull[relative]);
            if (!source.Contains("GetNextParam(") && !source.Contains("GetNextRandomValue(")) return true;
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(source))).ToLowerInvariant();
            return choiceRegistry.TryGetValue(relative, out var entry) && entry.Sha256 == hash;
        });
        var missingChoices = new List<string>();
        int rewrittenChoices = 0;
        var removals = new List<Removal>();
        var syntaxErrors = new List<SyntaxProblem>();
        foreach (var relative in selected)
        {
            var inputPath = relativeToFull[relative];
            var sourceText = preparationActions.TryGetValue(relative, out var preparation) ? preparation.BattleSource : File.ReadAllText(inputPath);
            var tree = CSharpSyntaxTree.ParseText(sourceText, new CSharpParseOptions(LanguageVersion.Latest), inputPath);
            foreach (var diagnostic in tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                syntaxErrors.Add(new SyntaxProblem(relative, diagnostic.ToString()));
            }
            var root = tree.GetCompilationUnitRoot();
            // Preserve original call-site locations through presentation stripping.
            // Running the stripper first keeps its source audit byte-for-byte accurate.
            var annotated = root.ReplaceNodes(root.DescendantNodes().OfType<InvocationExpressionSyntax>(),
                (original, current) => current.WithAdditionalAnnotations(new SyntaxAnnotation(
                    "choice-source-line", (original.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString())));
            var stripped = (CompilationUnitSyntax)new HeadlessRewriter(relative, policy, removals).Visit(annotated)!;
            var choices = new SeededChoicesRewriter(relative, sourceText, choiceRegistry);
            var withChoices = (CompilationUnitSyntax)choices.Visit(stripped)!;
            var rewritten = seededPolicySupported ? withChoices : stripped;
            missingChoices.AddRange(choices.Missing);
            rewrittenChoices += choices.Rewritten;
            var outputPath = Path.Combine(generatedSourceRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllText(outputPath, rewritten.NormalizeWhitespace().ToFullString() + Environment.NewLine);
        }

        File.WriteAllText(Path.Combine(outputRoot, "preparation_battle_actions.json"),
            JsonSerializer.Serialize(selected.Where(preparationActions.ContainsKey)
                .Select(path => new { file = path, sourceSha256 = SourceHash(File.ReadAllText(relativeToFull[path])),
                    baseFile = preparationActions[path].BaseFile,
                    baseSha256 = SourceHash(File.ReadAllText(relativeToFull[preparationActions[path].BaseFile])),
                    battleSource = preparationActions[path].BattleSource }), JsonOptions(true)));

        WriteRuntimeScaffold(outputRoot, options, refreshSpecialCardBody);
        if (seededPolicySupported)
            File.Copy(Path.Combine(AppContext.BaseDirectory, "OracleChoices.cs.txt"),
                Path.Combine(outputRoot, "runtime", "OracleChoices.cs"), overwrite: true);
        else
            File.WriteAllText(Path.Combine(outputRoot, "runtime", "OracleChoices.cs"), """
                internal static class OracleChoices
                {
                    public static long Draws => 0;
                    public static object[] Decisions => System.Array.Empty<object>();
                    public static void Configure(uint? seed) { }
                }
                """);
        File.WriteAllText(Path.Combine(outputRoot, "runtime", "OracleChoiceCoverage.cs"),
            "internal static class OracleChoiceCoverage { public const bool Complete = " +
            (seededPolicySupported && missingChoices.Count == 0 ? "true" : "false") + "; }");
        File.WriteAllText(Path.Combine(outputRoot, "seeded_rng_coverage.json"),
            JsonSerializer.Serialize(new { allCards = options.AllCards, seededPolicySupported, reviewedChoices = rewrittenChoices, rewrittenChoices = seededPolicySupported ? rewrittenChoices : 0, missingChoices }, JsonOptions(true)));

        var report = new GenerationReport(
            SchemaVersion: 1,
            SourceRoot: sourceRoot,
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            SelectedFiles: selected.ToArray(),
            CardIds: options.CardIds,
            AllCards: options.AllCards,
            MissingCardSources: missingCardSources.ToArray(),
            RemovedPresentationStatements: removals,
            SyntaxProblems: syntaxErrors);
        File.WriteAllText(
            Path.Combine(outputRoot, "generation-report.json"),
            JsonSerializer.Serialize(report, JsonOptions(writeIndented: true)) + Environment.NewLine);
        Console.WriteLine($"Generated {selected.Count} source files in {outputRoot}");
        Console.WriteLine($"Removed {removals.Count} presentation-only statements; report: generation-report.json");
        if (missingCardSources.Count != 0)
        {
            Console.WriteLine($"No Card_N action source for {string.Join(',', missingCardSources)}; retained executor/fallback handling.");
        }
        if (syntaxErrors.Count != 0)
        {
            Console.WriteLine($"Preserved {syntaxErrors.Count} decompiler syntax diagnostics in the report.");
        }
    }

    private sealed record PreparationBattleAction(string BaseFile, string BattleSource);

    private static string SourceHash(string source) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source))).ToLowerInvariant();

    private static Dictionary<string, PreparationBattleAction> ExtractPreparationBattleActions(
        IReadOnlyDictionary<string, string> relativeToFull)
    {
        var actions = new Dictionary<string, PreparationBattleAction>();
        var preparationMethods = new HashSet<string> {
            "OnRefined", "OnOpeningReadyLayer", "OnExecuteReadyLayer", "OnFinishReadyLayer" };
        foreach (var relative in relativeToFull.Keys.Where(path =>
            System.Text.RegularExpressions.Regex.IsMatch(path, @"^Card_[0-9]+\.cs$")))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(relativeToFull[relative])).GetCompilationUnitRoot();
            var card = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
            var parent = card.BaseList?.Types.Select(type => type.Type.ToString())
                .FirstOrDefault(name => name is "CardReadyLayerActionBase" or "RefineCardActionBase");
            if (parent is null) continue;
            // Refuse unreviewed battle overrides, constructors, or stateful fields.
            // Only the preparation entry points and UI request flag are omitted.
            foreach (var member in card.Members)
            {
                if (member is MethodDeclarationSyntax method && preparationMethods.Contains(method.Identifier.ValueText)) continue;
                if (member is PropertyDeclarationSyntax property && property.Identifier.ValueText == "needSelfInfoReq") continue;
                throw new InvalidOperationException($"Unreviewed preparation-card battle member: {relative}: {member.Kind()}");
            }
            string baseFile = parent + ".cs";
            Require(relativeToFull, baseFile);
            var parentRoot = CSharpSyntaxTree.ParseText(File.ReadAllText(relativeToFull[baseFile])).GetCompilationUnitRoot();
            var overrides = parentRoot.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(method => method.Modifiers.Any(SyntaxKind.OverrideKeyword)).ToArray();
            if (overrides.Length != 1 || overrides[0].Identifier.ValueText != "OnExecuted" ||
                overrides[0].Body?.Statements.Count != 1 ||
                overrides[0].Body!.Statements[0] is not ReturnStatementSyntax statement ||
                statement.Expression?.ToString() != "UniTask.CompletedTask")
                throw new InvalidOperationException($"Unreviewed preparation battle behavior: {baseFile}");
            var generated = "using Cysharp.Threading.Tasks;\npublic class " + card.Identifier.ValueText +
                " : CardActionBase\n{\n" + overrides[0].ToFullString() + "\n}\n";
            actions.Add(relative, new PreparationBattleAction(baseFile, generated));
        }
        return actions;
    }

    private static string ExtractRefreshSpecialCardBody(
        IReadOnlyDictionary<string, string> relativeToFull)
    {
        const string relative = "CardItem.cs";
        Require(relativeToFull, relative);
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(relativeToFull[relative]))
            .GetCompilationUnitRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(node => node.Identifier.ValueText == "RefreshSpecialCard")
            ?? root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .SingleOrDefault(node => node.Identifier.ValueText == "RefreshPlayerCardFace")
            ?? throw new InvalidOperationException("Required current special-card dispatch was not found.");
        bool cardFaceDispatch = method.Identifier.ValueText == "RefreshPlayerCardFace";
        if (method.Body is null)
        {
            throw new InvalidOperationException(
                "CardItem.RefreshSpecialCard has no source body.");
        }
        var stateful = method.Body.Statements.Where(statement =>
            statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(invocation =>
                invocation.Expression is MemberAccessExpressionSyntax member &&
                member.Name.Identifier.ValueText == (cardFaceDispatch ? "UpdateCardFace" : "UpdateCardInfo"))).ToArray();
        if (stateful.Length == 0)
        {
            throw new InvalidOperationException(
                "CardItem.RefreshSpecialCard contains no UpdateCardInfo dispatch.");
        }
        if (cardFaceDispatch)
        {
            var calls = stateful.SelectMany(statement => statement.DescendantNodesAndSelf()
                .OfType<InvocationExpressionSyntax>()).Where(call => call.Expression is MemberAccessExpressionSyntax member &&
                member.Name.Identifier.ValueText == "UpdateCardFace").Select(call => call.Expression.ToString()).ToArray();
            if (!calls.SequenceEqual(new[] { "Card_19.UpdateCardFace", "Card_126.UpdateCardFace", "Card_326.UpdateCardFace" }))
                throw new InvalidOperationException("Current special-card rule dispatch changed.");
            var remainder = method.Body.Statements.Except(stateful).Select(statement => statement.NormalizeWhitespace().ToFullString()).ToArray();
            if (!remainder.SequenceEqual(new[] { "SetPlayerContext(bpData, useLastRoundData);", "RefreshDescription();", "RefreshAllTypeFlag(bpData, useLastRoundData);" }))
                throw new InvalidOperationException("Unreviewed operation outside the special-card rule dispatch.");
        }
        return string.Join(Environment.NewLine,
            stateful.Select(statement => statement.NormalizeWhitespace().ToFullString()));
    }

    private static void PrepareOutput(string outputRoot)
    {
        if (Directory.Exists(outputRoot))
        {
            var marker = Path.Combine(outputRoot, OutputMarker);
            if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(outputRoot).Any())
            {
                throw new InvalidOperationException(
                    $"Output directory is nonempty but is not a generated oracle: {outputRoot}");
            }
            foreach (var ownedDirectory in new[] { "src", "runtime" })
            {
                var path = Path.Combine(outputRoot, ownedDirectory);
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
        }
        else
        {
            Directory.CreateDirectory(outputRoot);
        }
        File.WriteAllText(Path.Combine(outputRoot, OutputMarker),
            "Generated by tools/game_oracle_builder.\n");
    }

    private static void WriteRuntimeScaffold(
        string outputRoot, Options options, string refreshSpecialCardBody)
    {
        var managedRoot = options.ManagedRoot is null ? null : Path.GetFullPath(options.ManagedRoot);
        var protobufHint = managedRoot is null ? null : Path.Combine(managedRoot, "wProtobuf.dll");
        var reference = protobufHint is not null && File.Exists(protobufHint)
            ? $"""
                <ItemGroup>
                  <Reference Include="wProtobuf">
                    <HintPath>{System.Security.SecurityElement.Escape(protobufHint)}</HintPath>
                    <Private>true</Private>
                  </Reference>
                </ItemGroup>
              """
            : string.Empty;
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net9.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>disable</Nullable>
                <LangVersion>latest</LangVersion>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
                <NoWarn>$(NoWarn);CS0169;CS0219;CS0649;CS1998</NoWarn>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="src/**/*.cs" />
                <Compile Include="runtime/**/*.cs" />
              </ItemGroup>
            {reference}
            </Project>
            """;
        File.WriteAllText(Path.Combine(outputRoot, "GameOracle.csproj"), project + Environment.NewLine);

        var runtimeRoot = Path.Combine(outputRoot, "runtime");
        Directory.CreateDirectory(runtimeRoot);
        File.WriteAllText(Path.Combine(runtimeRoot, "Program.cs"), RuntimeTemplates.Program);
        if (File.Exists(Path.Combine(options.SourceRoot, "XianMoStrategyFunctions.cs")))
            File.WriteAllText(Path.Combine(runtimeRoot, "XianMoModule.cs"), """
                public static class XianMoModule
                {
                    private static string loadedRoot;
                    private static System.Collections.Generic.List<Proto.XianMoStrategyConfig> configs;
                    public static Proto.XianMoStrategyConfig GetStrategyConfig(int id)
                    {
                        if (loadedRoot != ConfigManager.ConfigRoot)
                        {
                            configs = HeadlessConfigLoader.Load<Proto.XianMoStrategyConfig>(ConfigManager.ConfigRoot)
                                .FindAll(value => value.isAvailable);
                            loadedRoot = ConfigManager.ConfigRoot;
                        }
                        return configs.Find(value => value.id == id);
                    }
                }
                """);
        File.WriteAllText(
            Path.Combine(runtimeRoot, "HeadlessPresentation.cs"),
            RuntimeTemplates.HeadlessPresentation.Replace(
                "/*__REFRESH_SPECIAL_CARD__*/", refreshSpecialCardBody,
                StringComparison.Ordinal));
    }

    private static void Require(IReadOnlyDictionary<string, string> files, string relative)
    {
        relative = Normalize(relative);
        if (!files.ContainsKey(relative))
        {
            throw new FileNotFoundException($"Required source file is absent: {relative}");
        }
    }

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static JsonSerializerOptions JsonOptions(bool writeIndented = false) => new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = writeIndented,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

internal sealed class HeadlessRewriter : CSharpSyntaxRewriter
{
    private readonly string _relativePath;
    private readonly StripPolicy _policy;
    private readonly List<Removal> _removals;

    public HeadlessRewriter(string relativePath, StripPolicy policy, List<Removal> removals)
    {
        _relativePath = relativePath;
        _policy = policy;
        _removals = removals;
    }

    public override SyntaxNode? VisitUsingDirective(UsingDirectiveSyntax node)
    {
        var name = node.Name?.ToString() ?? string.Empty;
        if (_policy.PresentationNamespaces.Any(ns => name == ns || name.StartsWith(ns + ".", StringComparison.Ordinal)))
        {
            Record(node, "presentation using");
            return null;
        }
        if (name == "Cysharp.Threading.Tasks")
        {
            return SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("System.Threading.Tasks"))
                .WithTriviaFrom(node);
        }
        return base.VisitUsingDirective(node);
    }

    public override SyntaxNode? VisitFieldDeclaration(FieldDeclarationSyntax node)
    {
        if (node.Declaration.Type.ToString() == "TweenCallback")
        {
            Record(node, "presentation tween callback");
            return null;
        }
        return base.VisitFieldDeclaration(node);
    }

    public override SyntaxNode? VisitEventFieldDeclaration(EventFieldDeclarationSyntax node)
    {
        if (_relativePath == "BattleBuffManager.cs" && node.Declaration.Variables.Count == 1 &&
            node.Declaration.Variables[0].Identifier.ValueText == "onBuffChanged")
        {
            // The native subscriber is BattleCharacterUI.RefreshBuff. Detached
            // calculation reads the dictionary directly and has no subscriber.
            Record(node, "buff icon notification event");
            return null;
        }
        return base.VisitEventFieldDeclaration(node);
    }

    public override SyntaxNode? VisitBaseList(BaseListSyntax node)
    {
        var kept = node.Types.Where(type => type.Type.ToString() != "ILRComponentBase").ToArray();
        if (kept.Length == node.Types.Count)
        {
            return base.VisitBaseList(node);
        }
        Record(node, "Unity/ILRuntime component base");
        return kept.Length == 0 ? null : node.WithTypes(SyntaxFactory.SeparatedList(kept));
    }

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        var containingType = node.Parent as ClassDeclarationSyntax;
        var typeName = containingType?.Identifier.ValueText;
        var methodName = node.Identifier.ValueText;
        if (typeName == "BattleBuffManager" && methodName == "Remove")
        {
            if (node.Body?.Statements.SingleOrDefault() is not IfStatementSyntax removed ||
                removed.Condition.ToString() != "m_BattleTempData.buffs.Remove((int)buffType)" ||
                removed.Else != null || removed.Statement is not BlockSyntax removedBody ||
                removedBody.Statements.SingleOrDefault()?.ToString() != "this.onBuffChanged?.Invoke(buffType, 0);")
                throw new InvalidDataException("Native buff removal changed");
            return ReplaceBody(node, "{ m_BattleTempData.buffs.Remove((int)buffType); }",
                "retain buff removal without icon notification");
        }
        if ((node.Identifier.ValueText is "OnInit" or "OnDestroy") &&
            node.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.OverrideKeyword)))
        {
            Record(node, "component lifecycle method");
            return null;
        }
        if (typeName == "BattleCharacter")
        {
            switch (methodName)
            {
                case "InitData":
                    return ReplaceBody(node, """
                        {
                            this.battleExecuter = battleExecuter;
                            this.battleTempData = battleTempData;
                            buffManager = new BattleBuffManager(battleTempData);
                            m_TriggeredOpeningAffixes?.Clear();
                            characterUI = battleCharacterUI ?? new BattleCharacterUI();
                            await characterUI.InitData(battleTempData, flipCardFace: true, flipX);
                            if (characterUI.battleCardItems.Count == 0)
                            {
                                for (int gridNumber = 0; gridNumber < battleTempData.battleCardInfos.Count; gridNumber++)
                                {
                                    BattleCardInfo cardInfo = battleTempData.battleCardInfos[gridNumber];
                                    CardItem cardItem = new CardItem();
                                    cardItem.cardInfo.index = gridNumber;
                                    cardItem.cardInfo.position = CardPosition.Used;
                                    cardItem.InitData(cardInfo.id, new CardItemContext
                                    {
                                        playerData = battleTempData.playerData.publicData,
                                        useType = CardUseType.斗法阶段,
                                        skinId = CardSkinModule.GetCardSkinInData(cardInfo.id,
                                            battleTempData.playerData.publicData.cardSkins),
                                        cardSkins = battleTempData.playerData.publicData.cardSkins,
                                        zhaoShiEnhancementId = ResolveZhaoShiEnhancementId(cardInfo.id),
                                    });
                                    characterUI.battleCardItems.Add(cardItem);
                                }
                            }
                            m_TempBattleCardItems.Clear();
                            m_BattleDeck.Clear();
                            foreach (CardItem item in characterUI.battleCardItems)
                            {
                                if (item.showInBattle)
                                {
                                    m_TempBattleCardItems.Add(item);
                                    m_BattleDeck.Add(item);
                                }
                            }
                            m_CachedKeYinCardItem = null;
                            animator = CharacterBattleAnimatorPool.Spawn(transform, battleTempData.playerData.publicData);
                            m_IsDead = false;
                            int physique = GetLastRoundPermanentBuffValue(BuffType.TiPo);
                            if (physique > 0)
                            {
                                battleTempData.maxHp += physique;
                                buffManager.SetValue(BuffType.TiPo, physique);
                            }
                            int physiqueCap = GetLastRoundPermanentBuffValue(BuffType.TiPoShangXian);
                            if (physiqueCap > 0) buffManager.SetValue(BuffType.TiPoShangXian, physiqueCap);
                            ignoreHitBack = false;
                            await Task.CompletedTask;
                        }
                        """, "headless character initialization");
                case "EnableDemonEffect":
                case "PlayCharacterSoundBattleBegin":
                case "PlayCardSound":
                case "OnBattleWin":
                case "SpawnDefeatEffect":
                case "OnBattleLose":
                case "OnBattleEnd":
                case "SpawnPermanentEffect":
                case "ClearPermanentEffects":
                case "BeginBlock":
                case "EndBlock":
                case "OnBlockSucceed":
                case "OnBlockFailed":
                case "OnDead":
                    return ReplaceWithNoOp(node, "presentation-only character method");
                case "MoveTo":
                case "Return":
                    return ReplaceBody(node, "{ await Task.CompletedTask; }", "movement animation method");
                case "Attack" when node.ParameterList.Parameters.Count >= 2 &&
                                        node.ParameterList.Parameters[1].Type?.ToString().Contains("List<int>", StringComparison.Ordinal) == true:
                    return ReplaceBody(node, """
                        {
                            BattleCharacter dst = target ?? context.dst;
                            int attackCount = attacks.Count;
                            for (int i = 0; i < attackCount; i++)
                            {
                                CalculateAttack(context, dst, attacks[0]);
                                attacks.RemoveAt(0);
                            }
                            await Task.CompletedTask;
                        }
                        """, "attack animation shell; retained CalculateAttack order");
                case "Cast":
                    return ReplaceBody(node, "{ return new TrackEntry(); }", "cast animation method");
                case "ModifyHpWithFx":
                    return ReplaceBody(node, "{ ModifyHp(delta, showDelay, canRevive, fengRui); }", "HP presentation wrapper");
                case "ModifyMaxHpWithFx":
                    return ReplaceBody(node, "{ ModifyMaxHp(delta, showText); }", "Max HP presentation wrapper");
                case "SetAnimFX":
                    return ReplaceWithNoOp(node, "animation effect state");
                case "TryGetSkinColorEffect":
                    return ReplaceBody(node, "{ return originalFX; }", "skin presentation lookup");
                case "IsAnimationFXEmpty":
                    return ReplaceBody(node, "{ return true; }", "animation effect predicate");
            }
        }
        if (typeName == "BattleExecuter")
        {
            switch (methodName)
            {
                case "ExecuteReadyLayer":
                case "AdjustVirtualCameraSize":
                case "ShakeScreen":
                case "SetVisible":
                case "LoadBattleSceneAsync":
                case "OnHit":
                case "SetOffset":
                case "PlaySound":
                case "PrefetchBattleEffects":
                case "CollectEffects":
                    return ReplaceWithNoOp(node, "presentation-only executor method");
                case "OnEnd":
                    return ReplaceBody(node, "{ isExecuting = false; forceBreakExecuting = false; callback?.Invoke(); }",
                        "headless executor completion; retained state and callback order");
            }
        }
        if (typeName == "ThrowFuCardActionBase" && methodName == "OnExecuted")
        {
            return ReplaceBody(node, "{ await DoEffect(context.src, context.dst); }", "throw-talisman animation shell");
        }
        if (typeName == "CardActionBase" && methodName == "Execute")
        {
            return WrapWithTrace(node,
                "OracleTrace.CardStart(this, src, dst);",
                "OracleTrace.CardEnd(this, src, dst);");
        }
        if (typeName == "CardActionBase" && methodName == "ExecuteEffect")
        {
            return WrapWithTrace(node,
                "OracleTrace.EffectStart(this, src, dst);",
                "OracleTrace.EffectEnd(this, src, dst);");
        }
        if (typeName == "BattleCharacter" && methodName is
            "ModifyBuffValue" or "ModifyHp" or "ModifyMaxHp" or "ModifyDef" or "ModifyAnima" or
            "SetHp" or "SetMaxHp" or "CalculateAttack")
        {
            var arguments = string.Join(", ", node.ParameterList.Parameters
                .Where(parameter => !parameter.Modifiers.Any(SyntaxKind.OutKeyword))
                .Select(parameter => parameter.Identifier.Text));
            return WrapWithTrace(node,
                "var oracleBefore = OracleTrace.State(this.battleTempData);",
                $"OracleTrace.Character(\"{methodName}\", this, oracleBefore, new object[] {{ {arguments} }});");
        }
        return base.VisitMethodDeclaration(node);
    }

    private MethodDeclarationSyntax WrapWithTrace(
        MethodDeclarationSyntax node, string? before, string after)
    {
        var rewritten = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        if (rewritten.Body is null) return rewritten;
        var finallyClause = SyntaxFactory.FinallyClause(
            (BlockSyntax)SyntaxFactory.ParseStatement("{ " + after + " }"));
        var guarded = SyntaxFactory.TryStatement()
            .WithBlock(rewritten.Body)
            .WithFinally(finallyClause);
        var statements = new List<StatementSyntax>();
        if (before is not null) statements.Add(SyntaxFactory.ParseStatement(before));
        statements.Add(guarded);
        return rewritten.WithBody(SyntaxFactory.Block(statements));
    }

    private MethodDeclarationSyntax ReplaceWithNoOp(MethodDeclarationSyntax node, string reason)
    {
        var returnType = node.ReturnType.ToString();
        string body;
        if (returnType.Contains("UniTask", StringComparison.Ordinal) || returnType.Contains("Task", StringComparison.Ordinal))
            body = "{ await Task.CompletedTask; }";
        else if (returnType == "void")
            body = "{ }";
        else
            body = "{ return default; }";
        return ReplaceBody(node, body, reason);
    }

    private MethodDeclarationSyntax ReplaceBody(MethodDeclarationSyntax node, string body, string reason)
    {
        Record(node, reason);
        var rewrittenReturnType = (TypeSyntax)Visit(node.ReturnType)!;
        var rewrittenParameters = (ParameterListSyntax)Visit(node.ParameterList)!;
        var rewritten = node
            .WithReturnType(rewrittenReturnType)
            .WithParameterList(rewrittenParameters)
            .WithExpressionBody(null)
            .WithSemicolonToken(default)
            .WithBody(SyntaxFactory.ParseStatement(body) as BlockSyntax);
        return rewritten;
    }

    public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
    {
        var rewritten = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
        if (node.Identifier.ValueText is "BattleCharacter" or "BattleExecuter")
        {
            var transformMember = SyntaxFactory.ParseMemberDeclaration("public Transform transform { get; } = new Transform();")!;
            var gameObjectMember = SyntaxFactory.ParseMemberDeclaration("public GameObject gameObject { get; } = new GameObject();")!;
            rewritten = rewritten.WithMembers(rewritten.Members.Insert(0, gameObjectMember).Insert(0, transformMember));
            if (node.Identifier.ValueText == "BattleExecuter")
            {
                var finder = SyntaxFactory.ParseMemberDeclaration("private T FindILRComponent<T>(string name) where T : new() => new T();")!;
                var constructor = SyntaxFactory.ParseMemberDeclaration(
                    "public BattleExecuter() { m_BattleOpeningVM = new CinemachineVirtualCamera(); m_BattleFollowedVM = new CinemachineVirtualCamera(); }")!;
                rewritten = rewritten.WithMembers(rewritten.Members.Insert(0, constructor).Insert(0, finder));
            }
        }
        return rewritten;
    }

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        if (node.Expression.IsKind(SyntaxKind.BaseExpression) &&
            node.Name.Identifier.ValueText is "transform" or "gameObject")
        {
            return SyntaxFactory.IdentifierName(node.Name.Identifier).WithTriviaFrom(node);
        }
        return base.VisitMemberAccessExpression(node);
    }

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
    {
        if (node.Identifier.ValueText == "m_Transform")
        {
            return SyntaxFactory.IdentifierName("transform").WithTriviaFrom(node);
        }
        if (node.Identifier.ValueText == "UniTask")
        {
            return SyntaxFactory.IdentifierName("Task").WithTriviaFrom(node);
        }
        return base.VisitIdentifierName(node);
    }

    public override SyntaxNode? VisitGenericName(GenericNameSyntax node)
    {
        if (node.Identifier.ValueText == "UniTask")
        {
            return SyntaxFactory.GenericName(SyntaxFactory.Identifier("Task"), node.TypeArgumentList).WithTriviaFrom(node);
        }
        return base.VisitGenericName(node);
    }

    public override SyntaxNode? VisitExpressionStatement(ExpressionStatementSyntax node)
    {
        var compact = node.Expression.ToString();
        if (_relativePath == "BattleBuffManager.cs" && compact == "this.onBuffChanged?.Invoke(buffType, value)")
        {
            Record(node, "buff icon notification");
            return null;
        }
        if (node.Expression is AwaitExpressionSyntax awaited && awaited.Expression is IdentifierNameSyntax wait)
        {
            // A local holding an appearance/tween wait has no combat result.
            // Resolve its producer before deleting the wait itself.
            var method = node.Ancestors().OfType<MethodDeclarationSyntax>().First();
            var declaration = method.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .Single(v => v.Identifier.ValueText == wait.Identifier.ValueText);
            string initializer = declaration.Initializer?.Value.ToString() ?? "";
            if (initializer.Contains("UniTask.Delay(") || initializer.Contains(".PlayCardChangeTween("))
            {
                Record(node, "presentation local wait");
                return null;
            }
        }
        if (compact.Contains(".PlayCardChangeTween("))
        {
            Record(node, "card change tween");
            return null;
        }
        if (compact == "huiHeCount++" &&
            node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "Execute" &&
            node.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "BattleExecuter")
        {
            return SyntaxFactory.Block(
                (StatementSyntax)base.VisitExpressionStatement(node)!,
                SyntaxFactory.ParseStatement("OracleTrace.Turn(huiHeCount, firstCharacter, secondCharacter);"));
        }
        if (_policy.PresentationExpressionMarkers.Any(compact.Contains))
        {
            Record(node, "presentation expression");
            return null;
        }
        return base.VisitExpressionStatement(node);
    }

    public override SyntaxNode? VisitLocalDeclarationStatement(LocalDeclarationStatementSyntax node)
    {
        if (_relativePath == "BattleExecuter.cs")
        {
            if (node.Declaration.Variables.Any(v => v.Initializer?.Value.ToString() == "Time.frameCount"))
            {
                Record(node, "appearance scheduling frame");
                return null;
            }
            if (node.Declaration.Variables.Count == 1 && node.Declaration.Variables[0].Identifier.ValueText == "prepareDuringAppearance")
            {
                Record(node, "headless characters initialize before combat");
                return SyntaxFactory.ParseStatement("bool prepareDuringAppearance = false;");
            }
        }
        if (node.Declaration.Variables.Any(variable =>
                variable.Initializer is not null &&
                (variable.Initializer.Value.ToString().Contains(".PlayCardChangeTween(") || _policy.PresentationExpressionMarkers.Any(marker =>
                    variable.Initializer.Value.ToString().Contains(marker, StringComparison.Ordinal))))
            )
        {
            Record(node, "presentation local");
            return null;
        }
        return base.VisitLocalDeclarationStatement(node);
    }

    private void Record(SyntaxNode node, string reason)
    {
        var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        var text = node.ToString().Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length > 240)
        {
            text = text[..240] + "...";
        }
        _removals.Add(new Removal(_relativePath, line, reason, text));
    }
}

internal sealed record Options(
    string SourceRoot, string OutputRoot, string PolicyPath,
    string? ManagedRoot, int[] CardIds, bool AllCards, string? InputManifest)
{
    public static Options Parse(string[] args)
    {
        string? source = null;
        string? output = null;
        string? policy = null;
        string? managed = null;
        string? inputManifest = null;
        var allCards = false;
        var cards = new SortedSet<int>();
        for (var index = 0; index < args.Length; index++)
        {
            string Next(string flag)
            {
                if (++index >= args.Length) throw new ArgumentException($"Missing value after {flag}");
                return args[index];
            }
            switch (args[index])
            {
                case "--source": source = Next("--source"); break;
                case "--output": output = Next("--output"); break;
                case "--policy": policy = Next("--policy"); break;
                case "--managed": managed = Next("--managed"); break;
                case "--all-cards": allCards = true; break;
                case "--input-manifest": inputManifest = Next("--input-manifest"); break;
                case "--card": cards.Add(int.Parse(Next("--card"))); break;
                case "--cards":
                    foreach (var value in Next("--cards").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        cards.Add(int.Parse(value));
                    break;
                default: throw new ArgumentException($"Unknown argument: {args[index]}");
            }
        }
        if (source is null || output is null)
        {
            throw new ArgumentException("Usage: game-oracle-builder --source DIR --output DIR [--all-cards | --cards 1,2,...] [--policy FILE] [--input-manifest FILE]");
        }
        policy ??= Path.Combine(AppContext.BaseDirectory, "strip_policy.json");
        if (!File.Exists(policy))
        {
            var besideProject = Path.Combine(Directory.GetCurrentDirectory(), "tools", "game_oracle_builder", "strip_policy.json");
            policy = File.Exists(besideProject) ? besideProject : policy;
        }
        return new Options(source, output, policy, managed, cards.ToArray(), allCards, inputManifest);
    }
}

internal sealed class StripPolicy
{
    public int SchemaVersion { get; set; }
    public string[] CoreFiles { get; set; } = [];
    public string[] AlwaysInclude { get; set; } = [];
    public string[] PresentationNamespaces { get; set; } = [];
    public string[] PresentationExpressionMarkers { get; set; } = [];
    public string[] PresentationTypes { get; set; } = [];
}

internal sealed record Removal(string File, int Line, string Reason, string Text);
internal sealed record SyntaxProblem(string File, string Diagnostic);
internal sealed record GenerationReport(
    int SchemaVersion,
    string SourceRoot,
    DateTimeOffset GeneratedAtUtc,
    string[] SelectedFiles,
    int[] CardIds,
    bool AllCards,
    int[] MissingCardSources,
    List<Removal> RemovedPresentationStatements,
    List<SyntaxProblem> SyntaxProblems);

internal static class RuntimeTemplates
{
    public const string Program = """
        internal static class OracleProgram
        {
            internal static string NormalizeXianMoCounters(string json)
            {
                var battle = System.Text.Json.Nodes.JsonNode.Parse(json);
                foreach (string side in new[] { "p1", "p2" })
                {
                    if (battle?[side]?["privateData"]?["xianMoData"]?["counters"]
                        is not System.Text.Json.Nodes.JsonObject counters) continue;
                    // Scraped JSON can contain null values in this protobuf int map.
                    // Use the protobuf value default; this is preparation bookkeeping,
                    // not reconstruction of the original remaining-use count.
                    foreach (string key in counters.Select(pair => pair.Key).ToArray())
                        if (counters[key] is null) counters[key] = 0;
                }
                return battle.ToJsonString();
            }

            private static async System.Threading.Tasks.Task<int> Main(string[] args)
            {
                if (args.Length == 2 && args[0] == "--batch")
                {
                    foreach (var line in System.IO.File.ReadLines(args[1]))
                    {
                        var batchArgs = System.Text.Json.JsonSerializer.Deserialize<string[]>(line);
                        try
                        {
                            await Main(batchArgs);
                        }
                        catch (System.Exception exception)
                        {
                            OracleTrace.Close();
                            System.Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                            {
                                arguments = batchArgs, error = exception.ToString()
                            }));
                        }
                    }
                    return 0;
                }

                if (args.Length == 2 && args[0] == "--validate-configs")
                {
                    ConfigManager.Load(args[1]);
                    System.Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                    {
                        cards = ConfigManager.cardConfigDict.Count,
                        talents = ConfigManager.talentConfigs.Count,
                        levels = ConfigManager.levelConfigDict.Count,
                        fates = ConfigManager.fateStrategyConfigs.Count,
                        resonances = ConfigManager.talentResonanceConfigs.Count
                    }));
                    return 0;
                }

                if (args.Length == 3 && args[0] == "--dump-configs")
                {
                    ConfigManager.Load(args[1]);
                    var dumpOptions = new System.Text.Json.JsonSerializerOptions
                    {
                        IncludeFields = true,
                        WriteIndented = true
                    };
                    var dump = new
                    {
                        cards = ConfigManager.cardConfigDict.Values.OrderBy(value => value.id),
                        talents = ConfigManager.talentConfigs.OrderBy(value => value.id),
                        fateStrategies = ConfigManager.fateStrategyConfigs.OrderBy(value => value.id),
                        resonances = ConfigManager.talentResonanceConfigs.OrderBy(value => value.id)
                    };
                    await System.IO.File.WriteAllTextAsync(
                        args[2], System.Text.Json.JsonSerializer.Serialize(dump, dumpOptions));
                    System.Console.WriteLine(args[2]);
                    return 0;
                }

                string configs = null, replay = null, log = null;
                uint? seed = null;
                int round = 0;
                for (int i = 0; i < args.Length; i++)
                {
                    string Next(string flag)
                    {
                        if (++i >= args.Length) throw new System.ArgumentException("missing value after " + flag);
                        return args[i];
                    }
                    switch (args[i])
                    {
                        case "--configs": configs = Next(args[i]); break;
                        case "--replay": replay = Next(args[i]); break;
                        case "--round": round = int.Parse(Next(args[i])); break;
                        case "--seed": seed = uint.Parse(Next(args[i])); break;
                        case "--log": log = Next(args[i]); break;
                        default: throw new System.ArgumentException("unknown argument: " + args[i]);
                    }
                }
                if (configs != null && replay != null && round > 0)
                {
                    ConfigManager.Load(configs);
                    if (seed.HasValue && !OracleChoiceCoverage.Complete)
                        throw new System.NotSupportedException("Seeded battles require --all-cards and reviewed random-choice sites; see seeded_rng_coverage.json");
                    OracleChoices.Configure(seed);
                    OracleTrace.Configure(log);
                    OracleTrace.ReplayRound = round;
                    var options = new System.Text.Json.JsonSerializerOptions
                    {
                        IncludeFields = true,
                        PropertyNameCaseInsensitive = true
                    };
                    using var document = System.Text.Json.JsonDocument.Parse(
                        await System.IO.File.ReadAllTextAsync(replay));
                    Proto.BattleResult battle = null;
                    foreach (var element in document.RootElement.GetProperty("data").GetProperty("roundStats").EnumerateArray())
                    {
                        if (element.GetProperty("round").GetInt32() == round)
                        {
                            // Ranked records may encode optional enum/cosmetic
                            // fields as null, while protobuf-generated client
                            // fields are non-nullable. Normalize those omitted
                            // values to protobuf defaults.
                            string battleJson = element.GetRawText()
                                .Replace("\"scrollerOrnament\":null", "\"scrollerOrnament\":0")
                                .Replace("\"seasonMec\":null", "\"seasonMec\":0");
                            battle = System.Text.Json.JsonSerializer.Deserialize<Proto.BattleResult>(NormalizeXianMoCounters(battleJson), options);
                            break;
                        }
                    }
                    if (battle == null) throw new System.InvalidOperationException($"round {round} not found in {replay}");
                    if (string.IsNullOrEmpty(battle.mainViewId)) battle.mainViewId = battle.homePlayerId;
                    if (seed.HasValue && battle.battleParams.Count != 0)
                        throw new System.ArgumentException("--seed requires empty battleParams; replay and generated choices cannot be mixed");
                    int p1StartingLife = battle.p1.publicData.lastRoundData.life;
                    int p2StartingLife = battle.p2.publicData.lastRoundData.life;
                    BattleManager.Instance.currentScene = SceneType.斗法阶段;
                    BattleManager.Instance.replaying = true;
                    BattleManager.Instance.currentGameStatus.gameMode = Proto.GameMode.RankMode;
                    BattleManager.needLogBattleException = true;
                    var executer = new BattleExecuter();
                    var completed = new System.Threading.Tasks.TaskCompletionSource(
                        System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                    executer.Execute(battle, () => completed.TrySetResult(), visible: false);
                    if (await System.Threading.Tasks.Task.WhenAny(completed.Task,
                            System.Threading.Tasks.Task.Delay(System.TimeSpan.FromSeconds(30))) != completed.Task)
                        throw new System.TimeoutException("battle executor did not invoke its completion callback");
                    var left = executer.leftCharacter.battleTempData;
                    var right = executer.rightCharacter.battleTempData;
                    int leftToRightDelta = left.hp - right.hp;
                    int hpDelta = left.uid == battle.p1.publicData.uid ? leftToRightDelta : -leftToRightDelta;
                    string winner = leftToRightDelta > 0 ? left.uid : leftToRightDelta < 0 ? right.uid : battle.firstPlayerId;
                    BattleCharacter winnerCharacter = winner == left.uid
                        ? executer.leftCharacter : executer.rightCharacter;
                    BattleCharacter loserCharacter = winner == left.uid
                        ? executer.rightCharacter : executer.leftCharacter;
                    int rawDestinyDamage = executer.CalLifeDamage(winnerCharacter, loserCharacter);
                    int lifeBeforeDefeat = loserCharacter.characterUI.tempLife;
                    bool loserIsMirror = loserCharacter.battleTempData.playerData.publicData.isMirror;
                    if (!loserIsMirror)
                        loserCharacter.ShowDeathDamage(rawDestinyDamage);
                    int destinyDamage = loserIsMirror
                        ? rawDestinyDamage : lifeBeforeDefeat - loserCharacter.characterUI.tempLife;
                    var output = new
                    {
                        replay = System.IO.Path.GetFileName(replay),
                        round,
                        expected = new { winner = battle.winerId, hpDelta = battle.hpDelta,
                            destinyDamage = System.Math.Abs(battle.lifeDamage), turns = battle.huiHeCount },
                        actual = new { winner, hpDelta, destinyDamage, rawDestinyDamage, turns = OracleTrace.TurnCount },
                        left = OracleTrace.State(left),
                        right = OracleTrace.State(right),
                        errors = OracleTrace.Errors.ToArray(),
                        randomFallbacks = OracleTrace.RandomFallbackCount,
                        testSeed = seed,
                        rngDraws = OracleChoices.Draws,
                        generatedChoices = OracleChoices.Decisions,
                        randomOutcomesRemaining = executer.battleParamsQueue.Count
                    };
                    System.Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(output));
                    OracleTrace.Close();
                    return 0;
                }

                System.Console.Error.WriteLine("usage: GameOracle --validate-configs CONFIG_DIR | --dump-configs CONFIG_DIR OUTPUT.json | --configs DIR --replay FILE --round N [--log FILE] [--seed UINT32]");
                return 2;
            }
        }
        """;

    public const string HeadlessPresentation = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Proto;

        public struct Vector2
        {
            public float x, y;
            public Vector2(float x, float y) { this.x = x; this.y = y; }
            public static float Distance(Vector2 a, Vector2 b) => 0f;
            public static implicit operator Vector2(Vector3 value) => new(value.x, value.y);
        }

        public struct Vector3
        {
            public float x, y, z;
            public Vector3(float x, float y, float z = 0f) { this.x = x; this.y = y; this.z = z; }
            public static Vector3 zero => new(0f, 0f, 0f);
            public static Vector3 one => new(1f, 1f, 1f);
            public static Vector3 operator +(Vector3 a, Vector3 b) => a;
            public static Vector3 operator -(Vector3 a, Vector3 b) => a;
            public static Vector3 operator *(Vector3 a, float b) => a;
        }

        public struct Quaternion
        {
            public static Quaternion identity => new();
            public static Quaternion Euler(float x, float y, float z) => new();
        }
        public struct Color
        {
            public static Color red => new();
            public static Color green => new();
            public static Color blue => new();
            public static Color white => new();
        }

        public sealed class GameObject
        {
            public bool activeSelf;
            public Transform transform { get; }
            public GameObject() => transform = new Transform(this);
            internal GameObject(Transform transform) => this.transform = transform;
            public void SetActive(bool value) => activeSelf = value;
        }

        public class Transform
        {
            public Vector3 position;
            public Vector3 localPosition;
            public Vector3 localScale = Vector3.one;
            public Transform parent;
            public GameObject gameObject { get; }
            public Transform() => gameObject = new GameObject(this);
            internal Transform(GameObject gameObject) => this.gameObject = gameObject;
            public Transform transform => this;
        }

        public static class Mathf
        {
            public static int Abs(int value) => Math.Abs(value);
            public static int Min(int a, int b) => Math.Min(a, b);
            public static int Max(int a, int b) => Math.Max(a, b);
            public static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);
            public static int FloorToInt(float value) => (int)Math.Floor(value);
            public static int CeilToInt(float value) => (int)Math.Ceiling(value);
            public static float Pow(float x, float y) => (float)Math.Pow(x, y);
        }

        public static class Time
        {
            public static float time;
            public static float timeScale = 1f;
            public static float realtimeSinceStartup;
        }

        public static class Random
        {
            public static int Range(int minInclusive, int maxExclusive) =>
                OracleTrace.RandomFallback(minInclusive, maxExclusive);
        }

        public static class Screen { public static int width = 1920, height = 1080; }
        public static class Debug
        {
            public static void Log(object value) { }
            public static void LogError(object value) => OracleTrace.Error(value);
            public static void LogException(Exception value) => OracleTrace.Error(value);
        }

        public sealed class UnityEvent { public void Invoke() { } }
        public sealed class NoiseSettings { }
        public sealed class CinemachineVirtualCamera { public GameObject gameObject { get; } = new(); }
        public sealed class CinemachineBasicMultiChannelPerlin { }
        public sealed class CinemachineFramingTransposer { }
        public sealed class TrackEntry
        {
            public TrackAnimation Animation { get; } = new();
            public float TimeScale;
        }
        public sealed class TrackAnimation { public float Duration; }

        public sealed class BattleCharacterUI
        {
            public Transform transform { get; } = new();
            public Transform cardMovePosition { get; } = new();
            public List<CardItem> battleCardItems { get; } = new();
            public List<KeYinItem> keYinItems { get; } = new();
            public int hp, maxHp, anima, def, tempLife, exp;
            public Transform defItem { get; } = new();
            public Task InitData(Proto.BattleTempData data, bool flipCardFace, bool flipX)
            {
                hp = data.hp;
                maxHp = data.maxHp;
                anima = data.anima;
                def = data.def;
                tempLife = data.playerData.publicData.lastRoundData.life;
                if (tempLife == 0)
                    tempLife = data.playerData.publicData.life;
                exp = data.playerData.publicData.lastRoundData.exp;
                keYinItems.Clear();
                foreach (var id in data.battleKeYinCards)
                {
                    var item = new KeYinItem();
                    item.InitData(id, flipX);
                    keYinItems.Add(item);
                }
                return Task.CompletedTask;
            }
            public void SetVisible(bool visible) { }
            public void SetLifeLabel(string value) { }
            public void SetTipoUI(int value, int maximum) { }
            public void UpdateStatusBarPos(Vector3 value) { }
            public void RefreshBuff(Proto.BuffType type, int value) { }
            public void RefreshQiShiShangXian(int value) { }
            public void RefreshQiShiShangXian(int value, int maximum) { }
            public bool IsAllCardShown() => true;
            public void ShowBattleCards() { }
            public void FaceUpAllCards() { }
            public void EnableDemonEffect(bool active) { }
        }
        public sealed class BattleCharacterUIGroup
        {
            public BattleCharacterUI leftCharacterUI { get; } = new();
            public BattleCharacterUI rightCharacterUI { get; } = new();
        }
        public class BattleSceneBehaviourBase { public void OnWin() { } public void OnLose() { } }
        public sealed class BattleLayer
        {
            public BattleCharacterUI leftCharacterUI { get; } = new();
            public BattleCharacterUI rightCharacterUI { get; } = new();
            public GameObject allBattleSwitcher { get; } = new();
            public List<BattleSwitch> battleSwitches { get; } = new();
        }
        public class BattlePanel
        {
            public Transform transform { get; } = new();
            public BattleLayer battleLayer { get; } = new();
            public T FindILRSubPanel<T>() where T : new() => new();
            public void SetBlockActive(bool active, bool useTween) { }
        }
        public sealed class CardPanel
        {
            public List<CardItem> GetHandCards() => new();
        }
        public sealed class BattleSwitch
        {
            public Proto.BattleResult battleResult;
            public void Refresh(bool isFighting) { }
        }

        public class CharacterBattleAnimator
        {
            public int charId, skinNumber, skinColor;
            public bool isVisible = true;
            public string battleAnimationSuffix = string.Empty;
            public Transform transform { get; } = new();
            public Transform hpBarPoint { get; } = new();
            public Transform floatTextPoint { get; } = new();
            public Transform attackFxPoint { get; } = new();
            public Transform effectPoint { get; } = new();
            public Transform hitPoint { get; } = new();
            public Transform rootBone { get; } = new();
            public Transform headBone { get; } = new();
            public Vector3 facingDirection => new(1f, 0f, 0f);
            public object skeletonAnimation { get; } = new();
            public void SetIsReadyLayer(bool value) { }
            public void SetVisible(bool visible) => isVisible = visible;
            public void Reset(bool flipX) { }
            public void RefreshShadowParams(Color color, Vector3 rotation, Vector3 scale) { }
            public void RefreshWithBattlePlayerData(Proto.BattlePlayerData data)
            {
                charId = data.characterId;
                skinNumber = data.skinNumber;
            }
            public TrackEntry PlayReadyAnimation(object type) => new();
            public TrackEntry PlayAnimation(string name, bool loop = false, bool isExclusive = false) => new();
            public TrackEntry PlayAnimation(Proto.CharacterAnimClipType type, int parameter = 0, bool autoResume = true) => new();
            public TrackEntry PlayAnimation(Proto.CharacterAnimClipType type, string name) => new();
            public bool HasAnimation(string name) => false;
            public void AddAnimation(string name, bool loop, float delay) { }
            public void FollowHingeChainWithRoot(bool value) { }
            public void FollowHingeChainWithRoot(float value) { }
            public Task WaitForEvent(TrackEntry track, string eventName) => Task.CompletedTask;
            public Task WaitForEnd(TrackEntry track) => Task.CompletedTask;
            public void SetEffectActive(string name, bool active) { }
        }

        public static class CharacterBattleAnimatorPool
        {
            public static CharacterBattleAnimator Spawn(Transform parent, Proto.BattlePlayerData data)
            {
                var animator = new CharacterBattleAnimator();
                animator.RefreshWithBattlePlayerData(data);
                return animator;
            }
        }

        public sealed class CardItem
        {
            public readonly Proto.CardInfo cardInfo = new();
            public Proto.CardConfig sourceCardConfig;
            public Proto.CardConfig cardConfig;
            public Transform transform { get; } = new();
            public int skinId;
            public bool hadUsed, skip, showInBattle = true;
            public int actualCardSkinId => skinId;
            public CardUseType useType => context.useType;
            public void InitData(int cardId, CardUseType useType = default, int cardSkinId = 0, Dictionary<int, int> cardSkins = null)
            {
                cardInfo.id = cardId;
                sourceCardConfig = ConfigManager.cardConfigDict[cardId];
                cardConfig = sourceCardConfig.Clone();
                skinId = cardSkinId;
                context = new CardItemContext { useType = useType, skinId = cardSkinId, cardSkins = cardSkins };
            }
            public void InitData(Proto.CardConfig config, string overrideCardSprite = null, int cardSkinId = 0)
            {
                sourceCardConfig = config;
                cardConfig = config.Clone();
                cardInfo.id = config.id;
                skinId = cardSkinId;
            }
            private CardItemContext context;
            internal int zhaoShiEnhancementId { get => context.zhaoShiEnhancementId; set => context.zhaoShiEnhancementId = value; }
            public DescriptionContext descriptionContext { get; private set; } = new();
            internal CardItemContext GetCardContextSnapshot() => context;
            public void SetPlayerContext(Proto.BattlePlayerData data, bool previous = false)
            { context.playerData = data; context.useLastRoundData = previous; }
            public void RefreshDescription() { }
            public void ApplyCardFace(Proto.CardConfig config, string overrideCardSprite = null, int skinId = 0,
                Dictionary<int, int> cardSkins = null)
            {
                cardConfig = config; cardInfo.id = config.id; this.skinId = skinId;
                context.skinId = skinId; context.cardSkins = cardSkins; context.overrideCardSpriteName = overrideCardSprite;
            }
            internal void InitData(int cardId, CardItemContext initialContext, DescriptionContext initialDescriptionContext = null)
            {
                context = initialContext; descriptionContext = initialDescriptionContext ?? new DescriptionContext();
                sourceCardConfig = CardFactory.FindCardConfig(cardId);
                ApplyCardFace(sourceCardConfig.Clone(), initialContext.overrideCardSpriteName, initialContext.skinId, initialContext.cardSkins);
                if (initialContext.playerData != null)
                    RefreshSpecialCard(initialContext.playerData, initialContext.useLastRoundData);
            }
            public void Upgrade(CardUseType useType)
            {
                cardInfo.id += 10000; var next = context; next.useType = useType;
                InitData(cardInfo.id, next, descriptionContext);
            }
            public void LevelDown(CardUseType useType = default, bool skipped = false)
            {
                if (cardConfig.rarity == 0 || cardInfo.id == 19) return;
                cardInfo.id -= 10000; var next = context; next.useType = useType;
                InitData(cardInfo.id, next, descriptionContext);
            }
            public void RefreshSpecialCard(Proto.BattlePlayerData bpData, bool useLastRoundData = false)
            {
                /*__REFRESH_SPECIAL_CARD__*/
            }
            public void ShowCardInBattle(Transform target) { }
            public void ReturnCardInBattle() { }
            public void ReturnCardInBattleAndWait() { }
            public void NeedAnimaAnimation() { }
            public void SetGray() { }
            public void SetAnimaCost(int value) { }
            public void SetHpCost(int value) { }
            public void SetNameLabel(string value) { }
            public void SetNameLabel(string value, string overrideValue) { }
            public void SetDescription(string value = null) { }
            public DescriptionContext ResetDescriptionContext()
            {
                descriptionContext = new DescriptionContext
                { formatArguments = (string[])descriptionContext.formatArguments?.Clone() };
                return descriptionContext;
            }
            public void ResetDescription() { ResetDescriptionContext(); }
            public void SetKeywordGray(string keyword) { descriptionContext.AddInactiveKeyword(keyword); }
        }

        public sealed class KeYinItem
        {
            public Proto.KeYinCardConfig cardConfig { get; private set; }
            public Transform transform { get; } = new();
            public void InitData(int id, bool unknown = false) =>
                cardConfig = id == 0 ? null : KeYinCardFactory.FindCardConfig(id);
            public void SetGray() { }
            public void SetUnknown() { }
        }

        public sealed class KeYinCardItem
        {
            public Proto.KeYinCardConfig cardConfig;
            public Transform transform { get; } = new();
            public static KeYinCardItem Spawn(Transform parent) => new();
            public void InitData(int id, CardUseType useType = default) =>
                cardConfig = KeYinCardFactory.FindCardConfig(id);
            public void InitParent(Transform origin, Transform root) { }
            public void InitLocation(Vector3 position, Vector3 angles, bool useTween) { }
            public bool IsPassive() => !string.IsNullOrEmpty(cardConfig.desc) && cardConfig.desc.Contains("[被动生效]");
            public void ShowCardInBattle(Transform target) { }
            public void ReturnCardInBattle() { }
        }

        public static class EffectDefine
        {
            public static Proto.CharacterAnimFX defaultCharacterAnimFX { get; } = new();
            public static Proto.CardFXConfig defaultCardFXConfig { get; } = new();
        }

        public static class CardConfigCloneExtensions
        {
            public static Proto.CardConfig Clone(this Proto.CardConfig source)
            {
                var target = new Proto.CardConfig();
                foreach (var field in typeof(Proto.CardConfig).GetFields())
                {
                    var value = field.GetValue(source);
                    if (value is System.Collections.IList list && field.FieldType.GetConstructor(Type.EmptyTypes) != null)
                    {
                        var copy = (System.Collections.IList)Activator.CreateInstance(field.FieldType);
                        foreach (var item in list) copy.Add(item);
                        field.SetValue(target, copy);
                    }
                    else field.SetValue(target, value);
                }
                return target;
            }
            public static bool CanUpgrade(this Proto.CardConfig value) => !value.noUpgrade;
            public static bool IsWuXingCard(this Proto.CardConfig value)
            {
                string name = value.name ?? string.Empty;
                return name.Contains("金灵") || name.Contains("木灵") || name.Contains("土灵") || name.Contains("水灵") || name.Contains("火灵");
            }
        }

        public static class HeadlessConfigLoader
        {
            public static List<T> Load<T>(string root, string name = null) where T : wProtobuf.IMessage, new()
            {
                name ??= typeof(T).Name;
                var bytes = System.IO.File.ReadAllBytes(System.IO.Path.Combine(root, name + ".pb"));
                var stream = new wProtobuf.MessageStream(Math.Max(262144, bytes.Length + 1024));
                stream.Write(bytes);
                var blocks = new Org.Xresloader.Pb.xresloader_datablocks();
                blocks.MergeFrom(stream);
                var result = new List<T>(blocks.data_block.Count);
                foreach (var block in blocks.data_block)
                {
                    stream.WritePos = 0;
                    stream.WriteBytes(block);
                    stream.ReadPos = 0;
                    var value = new T();
                    stream.ReadMessage(value);
                    result.Add(value);
                }
                return result;
            }
        }

        public static class ConfigManager
        {
            public static string ConfigRoot { get; private set; }
            public static Dictionary<int, Proto.CardConfig> cardConfigDict { get; } = new();
            public static Dictionary<Proto.Level, Proto.LevelConfig> levelConfigDict { get; } = new();
            public static List<Proto.CardFXConfig> cardFXConfigs { get; } = new();
            public static List<Proto.TalentConfig> talentConfigs { get; private set; } = new();
            public static List<Proto.FateStrategyConfig> fateStrategyConfigs { get; private set; } = new();
            public static List<Proto.TalentResonanceConfig> talentResonanceConfigs { get; private set; } = new();
            private static readonly Dictionary<Proto.BuffType, Proto.BuffCategory> BuffCategories = new();

            public static void Load(string root)
            {
                ConfigRoot = root;
                cardConfigDict.Clear();
                foreach (var value in HeadlessConfigLoader.Load<Proto.CardConfig>(root)) cardConfigDict[value.id] = value;
                levelConfigDict.Clear();
                foreach (var value in HeadlessConfigLoader.Load<Proto.LevelConfig>(root)) levelConfigDict[value.level] = value;
                talentConfigs = HeadlessConfigLoader.Load<Proto.TalentConfig>(root);
                fateStrategyConfigs = HeadlessConfigLoader.Load<Proto.FateStrategyConfig>(root);
                talentResonanceConfigs = HeadlessConfigLoader.Load<Proto.TalentResonanceConfig>(root);
                BuffCategories.Clear();
                foreach (var value in HeadlessConfigLoader.Load<Proto.BuffConfig>(root)) BuffCategories[value.type] = value.category;
            }

            public static Proto.TalentConfig GetTalentConfig(int id) => talentConfigs.Find(value => value.id == id);
            public static Proto.FateStrategyConfig GetFateStrategyConfig(int id) => fateStrategyConfigs.Find(value => value.id == id);
            public static Proto.BuffCategory GetBuffCategory(Proto.BuffType type) => BuffCategories.TryGetValue(type, out var value) ? value : default;
            public static int GetCardBaseId(int id)
            {
                int absolute = Math.Abs(id);
                int result = absolute % 10000 + absolute / 100000 * 100000;
                return id < 0 ? -result : result;
            }
            public static Proto.CharacterAnimClipConfig GetCharacterAnimClipConfig(params object[] values) => null;
            public static Proto.YiXianLuConfig GetYiXianLuConfig(string id) => null;
        }

        public static class TalentResonancePanel
        {
            public static Proto.TalentResonanceConfig GetResonanceTalentConfig(int id) =>
                ConfigManager.talentResonanceConfigs.Find(value => value.id == id);
        }

        public static class CardSkinModule
        {
            public static int GetCardSkinInData(int cardId, Dictionary<int, int> values) =>
                values != null && values.TryGetValue(cardId, out var skin) ? skin : 0;
        }

        public static class OpenManager { public static bool IsOpen(Proto.OpenType type, int param = 0) => true; }
        public class GameStatus
        {
            public Proto.GameMode gameMode = Proto.GameMode.RankMode;
            public Proto.BattlePlayerPrivateData playerPrivateData { get; } = new();
            public Proto.GameMode GetGameMode() => gameMode;
            public bool IsVersusRelateAll() => false;
            public bool IsHeavenlyTokenShowReplayPanel() => false;
            public Proto.BattleYiXianLuData battleYiXianLuData { get; } = new();
            public int round;
        }
        public sealed class BattleManager
        {
            public static BattleManager Instance { get; } = new();
            public static bool needLogBattleException;
            public static Proto.GameMode replayGameMode;
            public GameStatus currentGameStatus { get; } = new();
            public Proto.GameMode gameMode = Proto.GameMode.RankMode;
            public Proto.GameMode reviewOrgionMode;
            public SceneType currentScene;
            public bool isPlayingAllBattles, replaying, isJudge, isTowerMultiMode;
            public void ChangeSceneType(SceneType value) => currentScene = value;
            public void SwitchCamera(SceneType value, bool useTween) { }
        }

        public sealed record OracleCharacterState(
            string uid, int hp, int maxHp, int anima, int def,
            SortedDictionary<int, int> buffs);

        public static class OracleTrace
        {
            private static System.IO.TextWriter Writer = System.IO.TextWriter.Null;
            private static bool OwnsWriter;
            private static long Sequence;
            public static int TurnCount { get; private set; }
            public static int ReplayRound { get; set; }
            public static int RandomFallbackCount { get; private set; }
            public static List<string> Errors { get; } = new();

            public static void Configure(string path)
            {
                Close();
                Sequence = 0;
                TurnCount = 0;
                ReplayRound = 0;
                RandomFallbackCount = 0;
                Errors.Clear();
                if (string.IsNullOrEmpty(path)) return;
                if (path == "-") Writer = Console.Error;
                else
                {
                    Writer = new System.IO.StreamWriter(path, append: false) { AutoFlush = true };
                    OwnsWriter = true;
                }
            }

            public static OracleCharacterState State(Proto.BattleTempData data) => data == null
                ? new OracleCharacterState(null, 0, 0, 0, 0, new())
                : new OracleCharacterState(data.uid, data.hp, data.maxHp, data.anima, data.def,
                    new SortedDictionary<int, int>(data.buffs));

            public static void Error(object value)
            {
                string message = value?.ToString() ?? "null";
                Errors.Add(message);
                Console.Error.WriteLine(message);
                Write(new { kind = "error", message });
            }

            public static void Turn(int turn, BattleCharacter first, BattleCharacter second)
            {
                TurnCount = turn;
                Write(new { kind = "turn", turn, active = State(first?.battleTempData), opponent = State(second?.battleTempData) });
            }

            public static void CardStart(CardActionBase action, BattleCharacter src, BattleCharacter dst) =>
                Write(new { kind = "card-start", card = action?.cardConfig?.id ?? 0,
                    src = State(src?.battleTempData), dst = State(dst?.battleTempData) });

            public static void CardEnd(CardActionBase action, BattleCharacter src, BattleCharacter dst) =>
                Write(new { kind = "card-end", card = action?.cardConfig?.id ?? 0,
                    src = State(src?.battleTempData), dst = State(dst?.battleTempData) });

            public static void EffectStart(CardActionBase action, BattleCharacter src, BattleCharacter dst) =>
                Write(new { kind = "effect-start", action = action?.GetType().Name,
                    card = action?.cardConfig?.id ?? 0, attack = action?.cardConfig?.attack ?? 0,
                    attackCount = action?.cardConfig?.attackCount ?? 0,
                    src = State(src?.battleTempData), dst = State(dst?.battleTempData) });

            public static void EffectEnd(CardActionBase action, BattleCharacter src, BattleCharacter dst) =>
                Write(new { kind = "effect-end", action = action?.GetType().Name,
                    card = action?.cardConfig?.id ?? 0,
                    src = State(src?.battleTempData), dst = State(dst?.battleTempData) });

            public static void Character(string operation, BattleCharacter character,
                OracleCharacterState before, object[] arguments) =>
                Write(new { kind = "mutation", operation, before,
                    arguments = arguments.Select(value => value is BattleCharacter target
                        ? target.battleTempData?.uid : value?.ToString()).ToArray(),
                    character = State(character?.battleTempData) });

            public static int RandomFallback(int minInclusive, int maxExclusive)
            {
                RandomFallbackCount++;
                int value = minInclusive;
                Write(new { kind = "random-fallback", minInclusive, maxExclusive, value });
                return value;
            }

            private static void Write(object value)
            {
                if (ReferenceEquals(Writer, System.IO.TextWriter.Null)) return;
                var envelope = new { sequence = ++Sequence, round = ReplayRound, turn = TurnCount, value };
                Writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(envelope));
            }

            public static void Close()
            {
                if (OwnsWriter) Writer.Dispose();
                Writer = System.IO.TextWriter.Null;
                OwnsWriter = false;
            }
        }

        public static class ProjectUtils
        {
            public static void PlayCharacterSound(string value) { }
            public static bool CanShowBattleReplayPanel() => false;
        }
        public static class YuanGuManager
        {
            public static int CalcLifeDamage(BattleCharacter winner, BattleCharacter loser, int delta) => Math.Abs(delta);
            public static Task OnBattleStart(BattleCharacter character) => Task.CompletedTask;
        }
        public static class CommonUtils { public static void DelaySecondDoAction(float delay, Action callback) => callback?.Invoke(); }
        public static class KeYinCardFactory
        {
            private static string loadedRoot;
            private static Dictionary<int, Proto.KeYinCardConfig> configs;
            public static Dictionary<int, Proto.KeYinCardConfig> keYinCardConfigDict
            {
                get
                {
                    if (loadedRoot != ConfigManager.ConfigRoot)
                    {
                        configs = HeadlessConfigLoader.Load<Proto.KeYinCardConfig>(ConfigManager.ConfigRoot)
                            .ToDictionary(value => value.id);
                        loadedRoot = ConfigManager.ConfigRoot;
                    }
                    return configs;
                }
            }
            public static Proto.KeYinCardConfig FindCardConfig(int id) =>
                keYinCardConfigDict.TryGetValue(id, out var value) ? value : new();
        }
        public sealed class CharacterBattleAnimator_4000005 : CharacterBattleAnimator { public Proto.BuffType jiaShi; }
        public static class ILRPanelBase
        {
            public static T FindILRPanel<T>() where T : new() => new();
        }
        public sealed class BattleReplayPanel
        {
            public bool showSkipAnimationButton;
            public float curSpeed = 1f;
            public HeadlessPanel panel { get; } = new();
            public void Show() { }
            public void Hide() { }
        }
        public sealed class HeadlessPanel { public bool isShow; }
        public enum LanguageType { English, 繁體中文 }
        public sealed class HeadlessSettings { public LanguageType language; }
        public static class InternalSettingsManager { public static HeadlessSettings settings { get; } = new(); }
        public static class AssetNameUtil
        {
            public static string GetTmpSpriteFormatter(string value) => string.Empty;
            public static string GetBuffSpriteName(Proto.BuffType type) => string.Empty;
        }
        public static class TranslateUtil
        {
            public static string GetCardNameTranslate(int id) => $"Card_{id}";
            public static string GetCardDescTranslate(int id, Proto.CardConfig config) => config.desc;
            public static string GetBuffTranslate(Proto.BuffType id) => $"Buff_{(int)id}";
            public static string GetTalentTranslate(int id) => $"Talent_{id}";
            public static string GetCardKeywordTranslate(string value) => value;
        }
        public static class StringTranslateExtension
        {
            public static string Translate(this string value, object unused = null, string replacement = null) => replacement ?? value;
        }
        public enum ReadyAnimationType { Appearance, Jump }
        public enum Quality { Low, Medium, High }
        public sealed class SettingsData { public Quality quality; public bool shakeScreen; }
        public static class SettingsManager { public static SettingsData settings { get; } = new(); }
        public static class BattleSceneTransition
        {
            public static void Active() { }
            public static void Deactive() { }
            public static void CaptureOldScene() { }
            public static void CaptureNewScene() { }
            public static Task PlayTransitionAsync() => Task.CompletedTask;
        }
        public static class DebugGamePanel { public static bool inDebug; }
        public static class DebugBattleCommands { public static bool showReplay; }
        public static class DebugConsoleCommands { public static void SaveBattleResult() { } }
        public static class TencentClsLogListener { public static void WriteLog(string name, string value) { } }
        public sealed class HeadlessProtobufParser { public string EncodeToBase64(object value) => string.Empty; }
        public static class ProtobufParser { public static HeadlessProtobufParser main { get; } = new(); }
        public static class GameClientUtil { public static string uid = string.Empty; }
        """;
}
