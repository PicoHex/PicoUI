namespace PicoMermaid.Tests;

/// <summary>
/// The inputs the equivalence gate runs the current renderer and
/// <see cref="OldRenderer"/> through. Every shape the parser can branch on is
/// represented: supported flowchart and sequence diagrams, the single node,
/// <c>subgraph</c>, <c>==&gt;</c>, <c>-.-&gt;</c> and chain syntax that must
/// warn, <c>click</c>/<c>style</c>/<c>classDef</c> statements, <c>|edge
/// labels|</c>, empty and comment-only diagrams, CJK/emoji/combining labels,
/// over-long lines, text that is not a diagram at all, unterminated input and
/// raw control characters.
/// </summary>
internal static class EquivalenceCorpus
{
    /// <summary>
    /// Widths chosen around the template boundaries: the flowchart row is 9
    /// columns of art, so 9/10/11 are the "A --> B" fit/no-fit edges, and 0
    /// forces the degenerate fallback.
    /// </summary>
    public static readonly int[] Widths =
    [
        0,
        1,
        2,
        3,
        4,
        5,
        6,
        7,
        8,
        9,
        10,
        11,
        12,
        13,
        16,
        20,
        24,
        30,
        40,
        60,
        80,
        120,
        200,
        255,
        10_000,
    ];

    public static readonly (string Name, string Source)[] Cases =
    [
        ("flowchart lr", "flowchart LR\nA --> B"),
        ("flowchart td", "flowchart TD\nA --> B"),
        ("graph td", "graph TD\nA --> B"),
        ("bare graph header", "graph\nA --> B"),
        ("bare flowchart header", "flowchart\nA --> B"),
        ("header only", "flowchart LR"),
        ("empty source", ""),
        ("newline only", "\n"),
        ("trailing newline", "flowchart LR\n"),
        ("trailing blank line", "flowchart LR\n\n"),
        ("many trailing newlines", "flowchart LR\nA --> B\n\n\n\n"),
        ("indented header", "   flowchart LR\nA --> B"),
        ("lowercase sequencediagram is not a diagram", "sequencediagram\nA->>B"),
        ("uppercase Flowchart is not a diagram", "Flowchart LR\nA --> B"),
        ("flowchartx still matches the flowchart prefix", "flowchartx LR\nA --> B"),
        ("graphite still matches the graph prefix", "graphite\nA --> B"),
        ("single node", "flowchart TD\nA[Start]"),
        ("single node after an edge", "flowchart TD\nA --> B\nC[Forgotten]"),
        ("subgraph", "flowchart TD\nsubgraph S\nA --> B\nend"),
        ("subgraph without end", "graph LR\nA --> B\nsubgraph X"),
        ("thick arrow", "flowchart TD\nA ==> B"),
        ("dotted arrow", "flowchart TD\nA -.-> B"),
        ("tight dotted arrow", "flowchart LR\nA-.-B"),
        ("open link", "flowchart LR\nA --- B"),
        ("chain", "flowchart TD\nA --> B --> C"),
        ("tight chain", "flowchart LR\nA-->B-->C"),
        ("chain with wide labels", "flowchart LR\nA --> 😀B😀 --> C"),
        ("four node chain", "flowchart LR\nA --> B --> C --> D"),
        ("click statement", "flowchart TD\nclick A call cb()"),
        ("style statement", "flowchart TD\nstyle A fill:#fff"),
        ("classDef statement", "flowchart TD\nclassDef foo fill:#fff"),
        ("note statement", "flowchart TD\nnote right of A: hi"),
        ("edge label", "flowchart LR\nA -->|yes| B"),
        ("spaced edge label", "flowchart LR\nA --> |yes| B"),
        ("tight edge label", "flowchart LR\nA -->|yes|B"),
        ("empty edge label", "flowchart LR\nA -->||  B"),
        ("single pipe label", "flowchart LR\nA --> |"),
        ("double pipe label", "flowchart LR\nA --> ||"),
        ("label with spaces", "flowchart LR\nA -->|  two words  | B"),
        ("middle text arrow", "flowchart LR\nA -- text --> B"),
        ("empty nodes", "flowchart LR\n-->"),
        ("missing target", "flowchart LR\nA -->"),
        ("missing source", "flowchart LR\n--> B"),
        ("padded edge", "flowchart LR\n  A   -->   B  "),
        ("tabs around the edge", "flowchart LR\n\tA\t-->\tB\t"),
        ("crlf source", "flowchart LR\r\nA --> B\r\n"),
        ("trailing carriage return", "flowchart LR\nA --> B\r"),
        ("leading nul byte", "flowchart LR\n\u0000A --> B"),
        ("escape sequence in a label", "flowchart LR\nA\u001b[31m --> B\u0007"),
        ("unsupported diagram type", "classDiagram\nA --> B"),
        ("unsupported type with escape payload", "classDiagram\nA\u001b[31mB\u001b]0;PWNED\u0007"),
        ("not a diagram at all", "hello world"),
        ("whitespace only", "   "),
        ("escape only", "\u001b[31mred"),
        ("empty sequence diagram", "sequenceDiagram"),
        ("sequence header and newline", "sequenceDiagram\n"),
        ("sequence message", "sequenceDiagram\nAlice->>Bob: hi"),
        (
            "sequence with participants",
            "sequenceDiagram\nparticipant Alice\nparticipant Bob\nAlice->>Bob: hi"
        ),
        ("sequence message before declaration", "sequenceDiagram\nparticipant Alice\nAlice->>Bob"),
        ("sequence message without a colon", "sequenceDiagram\nAlice->>Bob"),
        ("sequence message with an empty label", "sequenceDiagram\nAlice->>Bob:"),
        ("sequence arrow at column zero", "sequenceDiagram\n->>Bob: x"),
        ("sequence missing target", "sequenceDiagram\nAlice->>: x"),
        ("sequence bare participant", "sequenceDiagram\nparticipant\nAlice->>Bob"),
        ("sequence empty participant name", "sequenceDiagram\nparticipant \nAlice->>Bob"),
        (
            "sequence duplicate participant",
            "sequenceDiagram\nparticipant Alice\nparticipant Alice\nAlice->>Bob: x"
        ),
        ("sequence label with a second colon", "sequenceDiagram\nA->>B: x:y"),
        ("sequence participant with spaces", "sequenceDiagram\nparticipant A B\nA B->>A B: x"),
        ("sequence trailing space label", "sequenceDiagram\nBob->>Alice: "),
        ("sequence unterminated escape", "sequenceDiagram\nA\u001b[31m->>"),
        ("cjk flowchart", "flowchart LR\n开始 --> 结束"),
        ("cjk labelled nodes", "flowchart LR\nA[长标签节点名称] --> B[另一个长标签]"),
        ("emoji target", "flowchart LR\nA --> 😀😀😀"),
        ("thumb and flag", "flowchart LR\n👍 --> 🇨🇳"),
        ("combining mark", "flowchart LR\ne\u0301 --> B"),
        ("zero width space", "flowchart LR\nA\u200bB --> C"),
        ("variation selector", "flowchart LR\nA\ufe0f --> B"),
        ("lone high surrogate", "flowchart LR\n\ud83d --> B"),
        ("cjk sequence", "sequenceDiagram\n参与者甲->>参与者乙: 你好世界"),
        (
            "cjk participants",
            "sequenceDiagram\nparticipant 张三\nparticipant 李四\n张三->>李四: 你好"
        ),
        ("duplicate edges", "flowchart LR\nA --> B\nA --> B"),
        ("fan out", "flowchart LR\nA --> B\nA --> C\nA --> D"),
        ("blank lines between edges", "flowchart LR\nA --> B\n\n\nC --> D"),
        ("thirty edges", ThirtyEdges()),
        ("very long ascii line", "flowchart TD\n" + new string('x', 5000)),
        (
            "very long ascii edge",
            "flowchart LR\n" + new string('x', 3000) + " --> " + new string('y', 3000)
        ),
        ("very long cjk line", "flowchart TD\n" + string.Concat(Enumerable.Repeat("宽", 800))),
        ("long sequence label", "sequenceDiagram\nA->>B: " + new string('z', 3000)),
    ];

    private static string ThirtyEdges()
    {
        var sb = new StringBuilder("flowchart LR\n");
        for (var i = 0; i < 30; i++)
            sb.Append('n').Append(i).Append(" --> m").Append(i).Append('\n');
        return sb.ToString();
    }
}
