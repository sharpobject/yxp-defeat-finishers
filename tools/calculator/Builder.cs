using System.Reflection;
using System.Text.Json;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class FinisherOracleBuilder
{
    public static int Main(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("HOT_DLL MANAGED_DIRECTORY OUTPUT DESCRIPTION_SOURCE");
        string hot = Path.GetFullPath(args[0]), managed = Path.GetFullPath(args[1]), output = Path.GetFullPath(args[2]);
        // The language builder already checks this one authored template table
        // against the installed Chinese catalog. Calculation needs those same
        // Chinese rule words, never the user's selected display language.
        var templateDeclaration = CSharpSyntaxTree.ParseText(File.ReadAllText(args[3])).GetRoot()
            .DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(v => v.Identifier.ValueText == "ChineseTemplates");
        var descriptions = templateDeclaration.Initializer!.Value.DescendantNodes()
            .OfType<AssignmentExpressionSyntax>().ToDictionary(
                a => ((LiteralExpressionSyntax)((ImplicitElementAccessSyntax)a.Left).ArgumentList.Arguments.Single().Expression).Token.ValueText,
                a => ((LiteralExpressionSyntax)a.Right).Token.ValueText);
        if (descriptions.Count == 0) throw new InvalidDataException("No verified Chinese card descriptions");
        string source = Path.Combine(output, "source"), raw = Path.Combine(output, "oracle"), target = Path.Combine(output, "runtime");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        var resolver = new UniversalAssemblyResolver(hot, false, ".NETFramework,Version=v4.7.2");
        resolver.AddSearchDirectory(managed);
        var decompiler = new CSharpDecompiler(hot, resolver, new DecompilerSettings { ThrowOnAssemblyResolveErrors = true });
        var policy = JsonSerializer.Deserialize<StripPolicy>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "strip_policy.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var needed = new HashSet<string>(policy.CoreFiles.Concat(policy.AlwaysInclude).Select(x => x.Replace('/', '.').Replace(".cs", "")))
        { "CardItem", "CardItemContext", "TemporaryCardFaceSnapshot", "CardExecutionContext", "BattleBuffManager", "ShiGuFunctions", "BattleCardClassification", "ZhaoShiAffixFunctions", "FaZeFunctions", "YiXianPai.CardItemComponents.DescriptionContext", "YiXianPai.CardItemComponents.OverrideTerm", "YiXianPai.CardItemComponents.ChengXinDescriptionSource", "CardReadyLayerActionBase", "XianMoStrategyFunctions", "Proto.CardConfig", "Proto.BattleResult", "Proto.PlayerData", "Proto.BattlePlayerData", "Proto.BattlePlayerPrivateData" };
        string inputHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(hot))).ToLowerInvariant();
        string sourceInput = Path.Combine(output, "input-sha256.txt");
        bool reuse = File.Exists(sourceInput) && File.ReadAllText(sourceInput) == inputHash;
        if (!reuse)
        {
            // Invalidate the decompiled source before replacing any of it. A
            // failed later generation must not leave an old hash over new files.
            File.Delete(sourceInput);
            Directory.Delete(source, true);
            Directory.CreateDirectory(source);
        }
        var types = decompiler.TypeSystem.MainModule.TypeDefinitions.Where(t =>
            needed.Contains(t.FullName) || (t.Namespace == "" && t.Name.StartsWith("Card_"))).ToArray();
        foreach (var t in types)
        {
            string file = Path.Combine(source, t.FullName.Replace('.', '/') + ".cs");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!reuse || !File.Exists(file)) File.WriteAllText(file, decompiler.DecompileTypeAsString(t.FullTypeName));
        }
        Console.WriteLine($"Decompiled {types.Length} current combat inputs");
        File.WriteAllText(sourceInput, inputHash);
        var options = new Options(source, raw, Path.Combine(AppContext.BaseDirectory, "strip_policy.json"), managed, [], true, null);
        // Build-time invocation of the maintained generator; no metadata code is emitted.
        try { typeof(Program).GetMethod("Generate", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [options, policy]); }
        catch (TargetInvocationException e) { throw e.InnerException!; }
        foreach (var file in Directory.EnumerateFiles(target, "*.cs")) File.Delete(file);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(raw, "src"), "*.cs"))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
            var rewritten = (CompilationUnitSyntax)new EmbeddedCalculatorRewriter(descriptions).Visit(root)!;
            Write(target, Path.GetFileName(file), rewritten);
        }
        var scaffold = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(raw, "runtime", "HeadlessPresentation.cs"))).GetCompilationUnitRoot();
        var omitted = new HashSet<string> { "ConfigManager", "HeadlessConfigLoader", "CardConfigCloneExtensions", "OracleTrace", "OracleCharacterState", "KeYinCardFactory", "XianMoModule", "BattleManager", "GameStatus", "TalentResonancePanel" };
        scaffold = scaffold.WithMembers(SyntaxFactory.List(scaffold.Members.Where(m => m is not BaseTypeDeclarationSyntax t || !omitted.Contains(t.Identifier.ValueText))));
        Write(target, "Presentation.cs", (CompilationUnitSyntax)new EmbeddedCalculatorRewriter(descriptions).Visit(scaffold)!);
        // These current native declarations replace the old CardItem-owned API.
        // Retain their actual data/copy and description-building operations.
        foreach (string name in new[] { "CardItemContext", "YiXianPai.CardItemComponents.DescriptionContext", "YiXianPai.CardItemComponents.OverrideTerm", "YiXianPai.CardItemComponents.ChengXinDescriptionSource" })
        {
            var definition = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(source, name.Replace('.', '/') + ".cs"))).GetCompilationUnitRoot();
            if (definition.Members.SingleOrDefault() is BaseNamespaceDeclarationSyntax space)
                definition = definition.WithMembers(space.Members).WithUsings(definition.Usings.AddRange(space.Usings));
            Write(target, name.Split('.').Last() + ".cs", (CompilationUnitSyntax)new EmbeddedCalculatorRewriter(descriptions).Visit(definition)!);
        }
        var config = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(source, "Proto", "CardConfig.cs"))).GetCompilationUnitRoot();
        var fields = config.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(t => t.Identifier.ValueText == "CardConfig").Members.OfType<FieldDeclarationSyntax>().Where(f => f.Modifiers.Any(SyntaxKind.PublicKeyword) && !f.Modifiers.Any(SyntaxKind.StaticKeyword)).ToArray();
        string clone = "using System.Collections.Generic; namespace YxpFinisherCalc { public static class CardConfigCopy { public static Proto.CardConfig Clone(this Proto.CardConfig src) { var dst = new Proto.CardConfig();\n";
        foreach (var f in fields) foreach (var v in f.Declaration.Variables)
        {
            string name = v.Identifier.ValueText, type = f.Declaration.Type.ToString();
            clone += type.StartsWith("List<") ? $"dst.{name} = src.{name} == null ? null : new {type}(src.{name});\n" : $"dst.{name} = src.{name};\n";
        }
        clone += "return dst; } public static bool CanUpgrade(this Proto.CardConfig c) => !c.noUpgrade; public static bool IsWuXingCard(this Proto.CardConfig c) => c.name != null && (c.name.Contains(\"金灵\") || c.name.Contains(\"木灵\") || c.name.Contains(\"土灵\") || c.name.Contains(\"水灵\") || c.name.Contains(\"火灵\")); } }";
        File.WriteAllText(Path.Combine(target, "CardConfigCopy.cs"), clone);
        string factories = "namespace YxpFinisherCalc { public static class ActionFactory { public static CardActionBase Create(int cardId, BattleExecuter executor) { switch(CardFactory.GetBaseCardId(cardId)) {\n";
        foreach (var file in Directory.EnumerateFiles(target, "Card_*.cs"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name.Substring(5), out int id)) factories += $"case {id}: return new {name}();\n";
        }
        factories += "default: return executor.context.isPlayingAllBattles ? new FallbackCardAction() : executor.fallbackAction; } } } }";
        File.WriteAllText(Path.Combine(target, "ActionFactory.cs"), factories);
        string copies = "using System.Collections.Generic; namespace YxpFinisherCalc { public static class InputCopy {\n";
        foreach (var name in new[] { "BattleResult", "PlayerData", "BattlePlayerData", "BattlePlayerPrivateData" })
        {
            var definition = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(source, "Proto", name + ".cs"))).GetCompilationUnitRoot();
            copies += $"public static Proto.{name} Copy(Proto.{name} src) {{ if(src == null) return null; var dst = new Proto.{name}();\n";
            foreach (var field in definition.DescendantNodes().OfType<ClassDeclarationSyntax>().Single(t => t.Identifier.ValueText == name).Members.OfType<FieldDeclarationSyntax>().Where(f => f.Modifiers.Any(SyntaxKind.PublicKeyword) && !f.Modifiers.Any(SyntaxKind.StaticKeyword)))
            foreach (var v in field.Declaration.Variables)
            {
                string member = v.Identifier.ValueText;
                // Names are presentation-only; the detached calculation uses
                // player IDs and has no username reader.
                if (name == "BattlePlayerData" && member == "username") continue;
                if (name == "BattleResult" && (member == "p1" || member == "p2") || name == "PlayerData" && (member == "publicData" || member == "privateData")) copies += $"dst.{member} = Copy(src.{member});\n";
                else if (name == "BattlePlayerData" && member == "resonanceTalentFlags") copies += $"dst.{member} = src.{member} == null ? new {field.Declaration.Type}() : new {field.Declaration.Type}(src.{member});\n";
                else copies += $"dst.{member} = src.{member};\n";
            }
            copies += "return dst; }\n";
        }
        copies += "} }";
        File.WriteAllText(Path.Combine(target, "InputCopy.cs"), copies);
        return 0;
    }
    static void Write(string dir, string name, CompilationUnitSyntax unit)
    {
        var wrapped = SyntaxFactory.CompilationUnit().WithMembers(SyntaxFactory.SingletonList<MemberDeclarationSyntax>(
            SyntaxFactory.NamespaceDeclaration(SyntaxFactory.ParseName("YxpFinisherCalc")).WithUsings(unit.Usings).WithMembers(unit.Members)));
        File.WriteAllText(Path.Combine(dir, name), wrapped.NormalizeWhitespace().ToFullString());
    }
}

internal sealed class EmbeddedCalculatorRewriter : CSharpSyntaxRewriter
{
    readonly IReadOnlyDictionary<string, string> descriptions;
    public EmbeddedCalculatorRewriter(IReadOnlyDictionary<string, string> descriptions) => this.descriptions = descriptions;
    string ownerType = "";
    public override SyntaxNode? VisitUsingDirective(UsingDirectiveSyntax node) => node.Name?.ToString() is "System.Threading.Tasks" or "YiXianPai.CardItemComponents" or "I2.Loc" or "UnityEngine" ? null : base.VisitUsingDirective(node);
    public override SyntaxNode? VisitAwaitExpression(AwaitExpressionSyntax node) => Visit(node.Expression);
    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        string type = (node.Parent as ClassDeclarationSyntax)?.Identifier.ValueText ?? "", name = node.Identifier.ValueText;
        if (type == "CardFactory" && name == "FindCardAction" && node.ParameterList.Parameters.Count == 1 && node.ParameterList.Parameters[0].Type?.ToString() == "int")
        {
            // Filled by the final preparation step from the selected Card_N declarations.
            return SyntaxFactory.ParseMemberDeclaration("public static CardActionBase FindCardAction(int cardId, BattleExecuter executor) { if(executor.context.isPlayingAllBattles) return ActionFactory.Create(cardId, executor); if(!executor.actions.TryGetValue(cardId, out var action)) { action = ActionFactory.Create(cardId, executor); executor.actions.Add(cardId, action); } return action; }");
        }
        if (type == "CardFactory" && name == "FindCardAction") node = node.AddParameterListParameters(SyntaxFactory.Parameter(SyntaxFactory.Identifier("executor")).WithType(SyntaxFactory.ParseTypeName("BattleExecuter")));
        if (type == "ChengXinDescriptionSource" && name == "GetText")
        {
            string cases = string.Join(" ", descriptions.Select(pair => "case " + JsonSerializer.Serialize(pair.Key) + ": return " + JsonSerializer.Serialize(pair.Value) + ";"));
            return node.WithBody((BlockSyntax)SyntaxFactory.ParseStatement("{ switch (term) { " + cases + " default: throw new System.InvalidOperationException(\"Unreviewed calculation description\"); } }"));
        }
        if (type == "Card_326" && (name == "UpdateCardInfo" || name == "UpdateCardFace")) return node.WithBody(SyntaxFactory.Block()); // Preparation-only hand-card caption; battle action is empty.
        if (type == "OpenManager" && name == "IsOpen") return SyntaxFactory.ParseMemberDeclaration("public static bool IsOpen(Proto.OpenType type, int param = 0) => global::OpenManager.IsOpen(type, param);");
        if (type == "Mathf" && name == "Clamp") return SyntaxFactory.ParseMemberDeclaration("public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;");
        if (type == "BattleExecuter" && name == "ApplyCameraViewport") return null;
        if (type == "BattleExecuter" && name == "IsBattleReplay")
            return SyntaxFactory.ParseMemberDeclaration("private bool IsBattleReplay(Proto.BattleResult result) => context.replaying || result != null && context.hasGameStatus && result.round < context.statusRound;");
        if (type == "BattleExecuter" && name == "LogBattleParamFailure")
            return node.WithBody(SyntaxFactory.Block(SyntaxFactory.ParseStatement("throw new System.InvalidOperationException(\"Combat calculation exhausted the recorded random outcomes\");")));
        if (name == "FindILRComponent" || name == "FindILRPanel" || name == "FindILRSubPanel") return null;
        node = node.WithModifiers(SyntaxFactory.TokenList(node.Modifiers.Where(t => !t.IsKind(SyntaxKind.AsyncKeyword))));
        if (node.ReturnType.ToString() == "Task") node = node.WithReturnType(SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.VoidKeyword)));
        else if (node.ReturnType is GenericNameSyntax g && g.Identifier.ValueText == "Task") node = node.WithReturnType(g.TypeArgumentList.Arguments.Single());
        if (type == "BattleExecuter" && name == "OnHit") return node.WithBody(SyntaxFactory.Block());
        var value = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        if (value.Body == null) return value;
        string? before = null, after = null;
        if (type == "CardActionBase" && name == "Execute") { before = "context.src.battleExecuter.selection.CardStarted(this, context.src, context.dst);"; after = "context.src.battleExecuter.selection.CardEnded(this, context.src, context.dst);"; }
        if (type == "Card_1000045" && name == "OnExecuted") { before = "context.src.battleExecuter.selection.DirectAttackStarted(this, context.src, context.dst);"; after = "context.src.battleExecuter.selection.DirectAttackEnded(this, context.src, context.dst);"; }
        if (type == "BattleCharacter" && (name == "ModifyHp" || name == "SetHp")) after = "battleExecuter.selection.HpChanged(this);";
        if (after != null)
        {
            var statements = new List<StatementSyntax>();
            if (before != null) statements.Add(SyntaxFactory.ParseStatement(before));
            statements.Add(SyntaxFactory.TryStatement().WithBlock(value.Body).WithFinally(SyntaxFactory.FinallyClause((BlockSyntax)SyntaxFactory.ParseStatement("{" + after + "}"))));
            value = value.WithBody(SyntaxFactory.Block(statements));
        }
        return value;
    }
    public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
    {
        node = node.WithModifiers(SyntaxFactory.TokenList(node.Modifiers.Where(t => !t.IsKind(SyntaxKind.AsyncKeyword))));
        if (node.ReturnType is GenericNameSyntax g && g.Identifier.ValueText == "Task") node = node.WithReturnType(g.TypeArgumentList.Arguments.Single());
        else if (node.ReturnType.ToString() == "Task") node = node.WithReturnType(SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.VoidKeyword)));
        return base.VisitLocalFunctionStatement(node);
    }
    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        if (ownerType == "ZhaoShiAffixFunctions" && node.Expression.ToString() == "GetTemplateId")
        {
            if (node.ArgumentList.Arguments.Count != 1 ||
                node.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax name ||
                !name.Token.ValueText.StartsWith("Affix_", StringComparison.Ordinal) ||
                !int.TryParse(name.Token.ValueText.Substring(6), out int id))
                throw new InvalidDataException("Unresolved native affix template: " + node);
            return SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(id));
        }
        if (ownerType == "BattleExecuter" && node.Expression.ToString() == "IsBattleReplay")
            return node.WithArgumentList(SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(node.ArgumentList.Arguments[0])));
        if (ownerType == "ZhaoShiAffixFunctions" && node.Expression.ToString() == "GetMatchingAffix")
        {
            var name = node.ArgumentList.Arguments.Last().Expression as LiteralExpressionSyntax;
            if (node.ArgumentList.Arguments.Count != 2 || name == null ||
                !name.Token.ValueText.StartsWith("Affix_", StringComparison.Ordinal) ||
                !int.TryParse(name.Token.ValueText.Substring(6), out int id))
                throw new InvalidDataException("Unresolved native affix selector: " + node);
            node = node.WithArgumentList(node.ArgumentList.WithArguments(node.ArgumentList.Arguments.Replace(
                node.ArgumentList.Arguments[1], SyntaxFactory.Argument(SyntaxFactory.ParseExpression(id.ToString())))));
        }
        if (ownerType == "BattleExecuter" && node.Expression.ToString() == "gameStatus.GetGameMode")
            return SyntaxFactory.ParseExpression("context.gameMode");
        if (ownerType == "BattleExecuter" && node.Expression.ToString() == "BattleManager.Instance.currentGameStatus.IsVersusRelateAll")
            return SyntaxFactory.ParseExpression("context.isVersusRelateAll");
        if (ownerType is "Card_19" or "Card_126" && node.Expression is MemberAccessExpressionSyntax translation &&
            translation.Name.Identifier.ValueText == "Translate" && translation.Expression is LiteralExpressionSyntax literal)
        {
            string key = literal.Token.ValueText;
            if (descriptions.TryGetValue(key, out string? chinese))
                return SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(chinese));
            if (key.StartsWith("TalentCardDesc_", StringComparison.Ordinal) || key.StartsWith("CardExtraDesc_", StringComparison.Ordinal))
                throw new InvalidDataException("Unverified calculation description: " + key);
        }
        if (node.Expression.ToString() == "CardFactory.FindCardAction" || ownerType == "CardFactory" && node.Expression.ToString() == "FindCardAction")
        {
            string executor = ownerType == "CardFactory" ? "executor" : ownerType == "BattleExecuter" ? "this" :
                SourceCharacter(node) + ".battleExecuter";
            node = node.AddArgumentListArguments(SyntaxFactory.Argument(SyntaxFactory.ParseExpression(executor)));
        }
        var generic = node.Expression as GenericNameSyntax ?? (node.Expression as MemberAccessExpressionSyntax)?.Name as GenericNameSyntax;
        if (generic != null && generic.Identifier.ValueText is "FindILRComponent" or "FindILRPanel" or "FindILRSubPanel")
            return SyntaxFactory.ObjectCreationExpression(generic.TypeArgumentList.Arguments.Single()).WithArgumentList(SyntaxFactory.ArgumentList());
        return base.VisitInvocationExpression(node);
    }
    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        string member = node.ToString();
        if (ownerType == "BattleExecuter" && member == "gameStatus.battleYiXianLuData.yiXianLuId")
            return SyntaxFactory.ParseExpression("context.yiXianLuId");
        if (ownerType == "BattleCharacter" && member == "BattleManager.Instance.currentGameStatus.round")
            return SyntaxFactory.ParseExpression("battleExecuter.context.statusRound");
        if (member == "BattleManager.needLogBattleException") return SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression);
        if (member == "BattleManager.Instance" || member == "BattleManager.replayGameMode")
        {
            string owner = ownerType;
            string context = owner == "BattleExecuter" ? "context" : owner == "BattleCharacter" ? "battleExecuter.context" :
                SourceCharacter(node) + ".battleExecuter.context";
            return SyntaxFactory.ParseExpression(context + (member == "BattleManager.replayGameMode" ? ".replayGameMode" : ""));
        }
        return base.VisitMemberAccessExpression(node);
    }
    static string SourceCharacter(SyntaxNode node)
    {
        var method = node.Ancestors().OfType<MethodDeclarationSyntax>().First();
        var parameters = method.ParameterList.Parameters;
        var execution = parameters.FirstOrDefault(p => p.Type?.ToString() == "CardExecutionContext");
        if (execution != null) return execution.Identifier.ValueText + ".src";
        var character = parameters.FirstOrDefault(p => p.Type?.ToString() == "BattleCharacter");
        if (character != null) return character.Identifier.ValueText;
        throw new InvalidDataException("No native source character argument in " + method.Identifier.ValueText);
    }
    public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node)
    {
        if (node.IsKind(SyntaxKind.NotEqualsExpression) && node.Right.IsKind(SyntaxKind.NullLiteralExpression))
        {
            if (ownerType == "BattleExecuter" && node.Left.ToString() == "gameStatus")
                return SyntaxFactory.ParseExpression("context.hasGameStatus");
            if (ownerType == "BattleCharacter" && node.Left.ToString() == "BattleManager.Instance.currentGameStatus")
                return SyntaxFactory.ParseExpression("battleExecuter.context.hasGameStatus");
        }
        return base.VisitBinaryExpression(node);
    }
    public override SyntaxNode? VisitExpressionStatement(ExpressionStatementSyntax node)
    {
        var exp = node.Expression is AwaitExpressionSyntax a ? a.Expression : node.Expression;
        if (ownerType == "BattleExecuter" && exp is AssignmentExpressionSyntax presentation &&
            presentation.Left.ToString() == "battleTempData.username") return null;
        if (exp.ToString() == "Task.CompletedTask") return null;
        if (exp.ToString().StartsWith("Task.WhenAll(") || exp.ToString().Contains(".skinObservation.CaptureBattle(") || exp.ToString().Contains(".RefreshBattleSpeed(") || exp.ToString().Contains(".ShowWithSkipButton(")) return null;
        if (exp is InvocationExpressionSyntax add && add.Expression.ToString() == "tasks.Add") return SyntaxFactory.ExpressionStatement((ExpressionSyntax)Visit(add.ArgumentList.Arguments.Single().Expression)!);
        if (exp is InvocationExpressionSyntax call && call.Expression.ToString().StartsWith("OracleTrace."))
        {
            if (call.Expression.ToString() == "OracleTrace.Turn")
                return SyntaxFactory.ParseStatement("selection.TurnStarted(huiHeCount, firstCharacter, secondCharacter);");
            return null;
        }
        var value = (StatementSyntax)base.VisitExpressionStatement(node)!;
        if (ownerType == "BattleExecuter" && exp is AssignmentExpressionSyntax assignment && assignment.Left.ToString() == "huiHeCount" && assignment.Right.ToString().Contains("m_CurrentHuiHeCount"))
            return SyntaxFactory.Block(value, SyntaxFactory.ParseStatement("selection.TurnStarted(huiHeCount, firstCharacter, secondCharacter);"));
        if (node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "OnHit" &&
            node.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(c => c.Expression.ToString() == "ModifyHp"))
            return SyntaxFactory.Block(SyntaxFactory.ParseStatement("int finisherHpBefore = battleTempData.hp;"), value,
                SyntaxFactory.ParseStatement("battleExecuter.selection.Hit(this, damageInfo, finisherHpBefore);"));
        return value;
    }
    public override SyntaxNode? VisitBlock(BlockSyntax node)
    {
        var value = (BlockSyntax)base.VisitBlock(node)!;
        if (ownerType != "BattleCharacter" ||
            node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText != "ModifyBuffValue")
            return value;
        var statements = new List<StatementSyntax>();
        foreach (var statement in value.Statements)
        {
            statements.Add(statement);
            if (statement is LocalDeclarationStatementSyntax local && local.Declaration.Variables.Count == 1 &&
                local.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax call &&
                call.Expression.ToString() == "buffManager.ApplyDelta" &&
                call.ArgumentList.Arguments.Select(a => a.Expression.ToString()).SequenceEqual(new[] { "buffType", "delta" }))
            {
                // ApplyDelta returns the clamped amount actually removed. A
                // request to remove Guard from zero must not qualify the card.
                string applied = local.Declaration.Variables[0].Identifier.ValueText;
                statements.Add(SyntaxFactory.ParseStatement($"if (buffType == BuffType.HuTi && {applied} < 0) battleExecuter.selection.GuardConsumed(this);"));
            }
        }
        return value.WithStatements(SyntaxFactory.List(statements));
    }
    public override SyntaxNode? VisitIfStatement(IfStatementSyntax node)
    {
        // Replay-panel diagnostics and animation duration defaults do not take
        // part in calculation. In particular, a normal missing playback-time
        // warning must not become an oracle calculation error.
        if (ownerType == "BattleExecuter" && (node.Condition.ToString() == "ProjectUtils.CanShowBattleReplayPanel()" ||
            node.Condition.ToString() == "battleResult.battleTime == 0")) return SyntaxFactory.Block();
        bool resolved = ownerType == "BattleExecuter" && node.Condition.ToString() == "DeathCheck()" &&
            node.Ancestors().OfType<SwitchSectionSyntax>().Any(s => s.Labels.Any(l => l.ToString().Contains("CardActionExecuteResult.Succeed")));
        var value = (IfStatementSyntax)base.VisitIfStatement(node)!;
        return resolved ? value.WithCondition(SyntaxFactory.ParseExpression("selection.CardResolved(DeathCheck())")) : value;
    }
    public override SyntaxNode? VisitInterpolatedStringExpression(InterpolatedStringExpressionSyntax node)
    {
        var format = new System.Text.StringBuilder();
        var arguments = new List<ArgumentSyntax>();
        foreach (var part in node.Contents)
        {
            if (part is InterpolatedStringTextSyntax text) format.Append(text.TextToken.ValueText);
            else if (part is InterpolationSyntax item)
            {
                format.Append('{').Append(arguments.Count);
                if(item.AlignmentClause != null) format.Append(',').Append(item.AlignmentClause.Value.ToString());
                if(item.FormatClause != null) format.Append(':').Append(item.FormatClause.FormatStringToken.ValueText);
                format.Append('}');
                arguments.Add(SyntaxFactory.Argument((ExpressionSyntax)Visit(item.Expression)!));
            }
        }
        // Bind Unity's object[] overload, never the build SDK's newer span
        // overload and its compiler-generated inline-array helper methods.
        var values = SyntaxFactory.ArrayCreationExpression(SyntaxFactory.ParseTypeName("object[]") as ArrayTypeSyntax)
            .WithInitializer(SyntaxFactory.InitializerExpression(SyntaxKind.ArrayInitializerExpression,
                SyntaxFactory.SeparatedList(arguments.Select(a => a.Expression))));
        return SyntaxFactory.InvocationExpression(SyntaxFactory.ParseExpression("string.Format"),
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(new[] {
                SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(format.ToString()))),
                SyntaxFactory.Argument(values) })));
    }
    public override SyntaxNode? VisitLocalDeclarationStatement(LocalDeclarationStatementSyntax node) =>
        node.Declaration.Variables.Any(v => v.Identifier.ValueText == "oracleBefore") || node.Declaration.Type.ToString() == "List<Task>" ||
        ownerType == "BattleExecuter" && node.Declaration.Type.ToString() == "GameStatus" &&
        node.Declaration.Variables.Single().Initializer?.Value.ToString() == "BattleManager.Instance.currentGameStatus"
        ? null : base.VisitLocalDeclarationStatement(node);
    public override SyntaxNode? VisitTryStatement(TryStatementSyntax node)
    {
        bool trace = node.Finally?.Block.Statements.Any(s => s.ToString().Contains("OracleTrace.")) == true;
        var rewritten = (TryStatementSyntax)base.VisitTryStatement(node)!;
        return trace && rewritten.Catches.Count == 0 ? rewritten.Block : rewritten;
    }
    public override SyntaxNode? VisitArrowExpressionClause(ArrowExpressionClauseSyntax node) => node.Expression.ToString() == "Task.CompletedTask" ?
        SyntaxFactory.ArrowExpressionClause(SyntaxFactory.InvocationExpression(SyntaxFactory.ParseExpression("NoOp.Run"))) : base.VisitArrowExpressionClause(node);
    public override SyntaxNode? VisitReturnStatement(ReturnStatementSyntax node)
    {
        if (node.Expression?.ToString() == "Task.CompletedTask" || node.Expression is InvocationExpressionSyntax delay &&
            delay.Expression.ToString() == "Task.Delay") return SyntaxFactory.ReturnStatement();
        if (node.Expression != null && node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.ReturnType.ToString() == "void")
            return SyntaxFactory.Block(SyntaxFactory.ExpressionStatement((ExpressionSyntax)Visit(node.Expression)!), SyntaxFactory.ReturnStatement());
        return base.VisitReturnStatement(node);
    }
    public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
    {
        string previous = ownerType; ownerType = node.Identifier.ValueText;
        if (ownerType == "ZhaoShiAffixFunctions")
        {
            var methods = node.Members.OfType<MethodDeclarationSyntax>().ToDictionary(m => m.Identifier.ValueText);
            var registration = methods["GetCommonAffixes"].DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Single(c => c.Expression.ToString() == "RegisterCommonAffixes");
            var ids = registration.ArgumentList.Arguments.Select(a => int.Parse(a.Expression.ToString())).ToArray();
            if (ids.Length != ids.Distinct().Count()) throw new InvalidDataException("Duplicate native common affix");
            foreach (int id in ids)
            {
                var action = methods["Affix_" + id];
                if (action.ReturnType.ToString() != "Task" || !action.ParameterList.Parameters.Select(p => p.Type!.ToString())
                        .SequenceEqual(new[] { "CardExecutionContext", "ZhaoShiAffix" }))
                    throw new InvalidDataException("Native affix declaration changed: " + id);
            }
            var omitted = new HashSet<string> { "Execute", "GetCommonAffixes", "RegisterCommonAffixes", "GetTemplateId", "GetMatchingAffix" };
            node = node.WithMembers(SyntaxFactory.List(node.Members.Where(m => m is MethodDeclarationSyntax method &&
                !omitted.Contains(method.Identifier.ValueText))));
            string cases = string.Join(" ", ids.Select(id => $"case {id}: Affix_{id}(context, affix); return;"));
            node = node.AddMembers(SyntaxFactory.ParseMemberDeclaration("internal static void Execute(CardExecutionContext context, bool beforeEffect) { int id = context.cardItem.zhaoShiEnhancementId; if (id <= 0) return; var affix = FaZeModule.GetEnhancementConfig(id)?.affix; if (affix == null || RunsBeforeEffect(affix) != beforeEffect) return; switch(affix.id) { " + cases + " } }")!,
                SyntaxFactory.ParseMemberDeclaration("private static ZhaoShiAffix GetMatchingAffix(int enhancementId, int templateId) { if(enhancementId <= 0) return null; var affix = FaZeModule.GetEnhancementConfig(enhancementId)?.affix; return affix != null && affix.id == templateId ? affix : null; }")!);
        }
        var value = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
        if (node.Identifier.ValueText == "BattleExecuter") value = value.AddMembers(SyntaxFactory.ParseMemberDeclaration("public readonly SelectionCollector selection = new SelectionCollector();")!, SyntaxFactory.ParseMemberDeclaration("public Context context;")!, SyntaxFactory.ParseMemberDeclaration("public readonly System.Collections.Generic.Dictionary<int, CardActionBase> actions = new System.Collections.Generic.Dictionary<int, CardActionBase>();")!, SyntaxFactory.ParseMemberDeclaration("public readonly FallbackCardAction fallbackAction = new FallbackCardAction();")!);
        if (node.Identifier.ValueText == "CardFactory") value = value.WithMembers(SyntaxFactory.List(value.Members.Where(m => m is not FieldDeclarationSyntax)));
        ownerType = previous;
        return value;
    }
}
