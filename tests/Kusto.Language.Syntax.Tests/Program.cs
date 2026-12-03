using System;
using System.Linq;
using Kusto.Language;
using Kusto.Language.Editor;
using Kusto.Language.Syntax;

internal static class Program
{
    private static void Main()
    {
        foreach (var parser in new[] { ParserKind.Default, ParserKind.Grammar })
        {
            var globals = GlobalState.Default.WithParseOptions(ParseOptions.Default.WithParserKind(parser));
            foreach (var pattern in new[]
            {
                "(a)", "(a), (b)", "(a)-->(b)", "(a)<--(b)", "(a)--(b)",
                "(a)-[*1..1]->(b)", "(a)<-[*1..1]-(b)", "(a)-[*1..3]->(b)",
                "(a)-[*2..2]->(b)", "(a)-->(b)-->(c)", "(a)-->(b), (a)-->(c)",
                "(['request span'])-->(b)"
            })
            {
                Parse($"Traces | trace-match {pattern}", globals);
                Parse($"Traces | trace-match spans_returned = all {pattern}", globals);
                var code = Parse(
                    $"Traces | trace-match spans_returned = matching {pattern} " +
                    "where a.name == \"request\" and (a.status.code == \"Error\" or a.duration_nano > 1000) | take 10",
                    globals);
                var op = code.Syntax.GetDescendants<TraceMatchOperator>().Single();
                Check(op.Parameters.Count == 1, "Parameter was not preserved.");
                Check(op.WhereClause != null, "Where clause was not preserved.");
                Check(code.Syntax.GetDescendants<TakeOperator>().Count == 1, "Following pipe was consumed.");
                Check(KustoFacts.HasPipedInput(op), "Piped input was not recognized.");
                var clone = (TraceMatchOperator)op.Clone();
                Check(clone.ToString() == op.ToString(), "Clone changed the syntax.");
                Check(clone.Accept(new KindVisitor()) == SyntaxKind.TraceMatchOperator, "Generic visitor did not dispatch.");
                var visitor = new RecordingVisitor();
                clone.Accept(visitor);
                Check(visitor.Visited == clone, "Visitor did not dispatch.");
            }

            var fan = Parse("Traces | trace-match (a)-->(b), (a)-->(c)", globals)
                .Syntax.GetDescendants<TraceMatchOperator>().Single();
            Check(fan.Patterns.Count == 2, "Comma-separated patterns were not preserved.");
            Check(fan.Patterns[0].Element.PatternElements.Count == 3, "Pattern elements were not preserved.");
            var range = Parse("Traces | trace-match (a)-[*1..3]->(b)", globals)
                .Syntax.GetDescendants<GraphMatchPatternEdgeRange>().Single();
            Check(range.RangeStart.ToString() == "1" && range.RangeEnd.ToString() == "3", "Range bounds were not preserved.");

            foreach (var query in new[]
            {
                "Traces | trace-match",
                "Traces | trace-match where true",
                "Traces | trace-match (a),",
                "Traces | trace-match (a",
                "Traces | trace-match (a) where",
                "Traces | trace-match spans_returned =",
                "Traces | trace-match (a)-[*1..]->(b)",
                "Traces | trace-match (a) project a.name"
            })
            {
                var code = KustoCode.Parse(query, globals);
                Check(code.GetDiagnostics().Count > 0, $"Expected a syntax diagnostic: {query}");
            }

            var recovered = KustoCode.Parse("Traces | trace-match | take 10", globals);
            Check(recovered.Syntax.GetDescendants<TraceMatchOperator>().Count == 1, "Missing pattern lost operator.");
            Check(recovered.Syntax.GetDescendants<TakeOperator>().Count == 1, "Missing pattern lost following pipe.");

            Parse("G | graph-match cycles=none (a)-[e*1..3]->(b) where a.x == b.x project a.x", globals);
            Parse("G | graph-shortest-paths output=all (a)-->(b) project a.x", globals);
            Parse("Traces | trace-match (a) | project span_count", globals);
        }

        CheckCompletion("Traces | ", "trace-match");
        Check(!typeof(SyntaxVisitor).GetMethod("VisitTraceMatchOperator").IsAbstract,
            "Existing non-generic visitors would be required to implement a new abstract method.");
        Check(!typeof(SyntaxVisitor<int>).GetMethod("VisitTraceMatchOperator").IsAbstract,
            "Existing generic visitors would be required to implement a new abstract method.");
        Console.WriteLine("Trace-match syntax tests passed for both parsers, recovery, visitors, cloning and operator discovery.");
    }

    private static KustoCode Parse(string text, GlobalState globals)
    {
        var code = KustoCode.Parse(text, globals);
        Check(code.GetDiagnostics().Count == 0,
            $"Unexpected diagnostics for {text}: {string.Join("; ", code.GetDiagnostics().Select(d => d.Message))}");
        Check(code.Syntax.ToString(IncludeTrivia.All) == text, "Parsing did not preserve the source text.");
        return code;
    }

    private static void CheckCompletion(string text, string expected)
    {
        var items = new KustoCodeService(text).GetCompletionItems(text.Length).Items;
        Check(items.Any(i => i.DisplayText == expected),
            $"Missing completion '{expected}' for '{text}'. Found: {string.Join(", ", items.Select(i => i.DisplayText))}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class RecordingVisitor : DefaultSyntaxVisitor
    {
        public SyntaxNode Visited;
        protected override void DefaultVisit(SyntaxNode node) => Visited = node;
    }

    private sealed class KindVisitor : DefaultSyntaxVisitor<SyntaxKind>
    {
        protected override SyntaxKind DefaultVisit(SyntaxNode node) => node.Kind;
    }
}
