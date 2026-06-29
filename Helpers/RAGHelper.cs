using System.Text.RegularExpressions;

namespace Helpers;

internal class RAGHelper
{
  /*

var bm25 = new SimpleBm25();
bm25.AddDocuments(new[]
{
  new Document("doc-1", "Microsoft Agent Framework supports tool calling and orchestration."),
  new Document("doc-2", "BM25 is a lexical ranking algorithm for keyword retrieval."),
  new Document("doc-3", "Hybrid RAG combines BM25, vectors, and fusion techniques like RRF.")
});

var bm25Results = bm25.Search("bm25 hybrid retrieval")
  .Select(x => new RankedDocument(x.DocumentId, x.Score))
  .ToList();

var vectorResults = new List<RankedDocument>
{
  new("doc-3", 0.92),
  new("doc-1", 0.81),
  new("doc-2", 0.74)
};

var fused = ReciprocalRankFusion.Fuse(new[]
{
  bm25Results,
  vectorResults
});   

 */

  public sealed record RankedDocument(string DocumentId, double Score);

  /// <summary>
  /// </summary>
  public static class ReciprocalRankFusion
  {
    public static IReadOnlyList<RankedDocument> Fuse(
      IEnumerable<IReadOnlyList<RankedDocument>> rankedLists,
      int k = 60)
    {
      ArgumentNullException.ThrowIfNull(rankedLists);

      var fusedScores = new Dictionary<string, double>(StringComparer.Ordinal);

      foreach (var rankedList in rankedLists)
      {
        if (rankedList is null)
        {
          continue;
        }

        for (int i = 0; i < rankedList.Count; i++)
        {
          var doc = rankedList[i];
          var rank = i + 1;
          var contribution = 1.0 / (k + rank);

          fusedScores[doc.DocumentId] =
            fusedScores.TryGetValue(doc.DocumentId, out var current)
              ? current + contribution
              : contribution;
        }
      }

      return [.. fusedScores
        .OrderByDescending(x => x.Value)
        .ThenBy(x => x.Key, StringComparer.Ordinal)
        .Select(x => new RankedDocument(x.Key, x.Value))];
    }
  }


  public sealed record Document(string Id, string Text);
  public sealed record ScoredDocument(string DocumentId, double Score);

  /// <summary>
  /// BM25 ranks documents lexically using term frequency, inverse document frequency, and document length normalization.
  /// A common formula uses parameters k1 and b, with k1 typically around 1.2 to 2.0 and b around 0.75
  /// RRF works on ranked lists, not raw scores, and a standard form is to sum 1/(k+rank) for each document across retrievers. 
  /// This makes it a good fit for hybrid retrieval because BM25 and vector scores are not directly comparable
  /// k1 : how much extra occurrences keep helping
  /// Low k1​
  ///   (e.g. 0.5–1.0): score saturates quickly. The first occurrence of a term does most of the work; repeating the term many times adds little.
  /// Higher k1​
  ///   (e.g. 1.5–2.0+): saturation is slower. Multiple occurrences continue to matter more.
  ///
  /// b: how aggressively we punish long documents
  /// b=0: no length normalization. Long documents are not penalized and tend to win because they contain more terms.
  /// b=1: full normalization. Scores are strongly adjusted by∣D∣/avgdl. Long documents get significantly down‑weighted. 
  /// b≈0.75: middle‑ground default used by many implementations.
  ///
  /// When to change k1 and b (rule‑of‑thumb)
  /// 
  /// From empirical work and search‑engine practice:
  /// Start at k1=1.2,b=0.75.
  /// Adjust only if you see systematic issues, not individual bad queries.
  /// 
  /// Raise k1​ (toward 1.8–2.0) when:
  /// Documents are long and term repetition is meaningful (legal, standards, manuals, scientific PDFs).
  /// Domain jargon appears multiple times in truly relevant docs, and you want that to count.
  ///
  /// Lower k1​ (toward 0.8–1.0) when:
  /// Documents are short (tickets, FAQ entries, code snippets).
  /// You see spammy sections where a repeated keyword makes a document dominate results.
  ///
  /// Raise b (toward 0.9–1.0) when:
  /// Long documents dominate top‑k purely by length (lots of “giant” docs in your corpus).
  /// You want strong normalization to avoid “big policy PDF always wins”.
  ///
  /// Lower b (toward 0.3–0.5) when:
  /// Short docs are systematically favored and you know long docs are actually useful.
  /// Your corpus already has length‑normalized units (e.g. consistent chunks of similar size) so heavy normalization is redundant.
  /// 
  /// For chunked RAG corpora (fixed window sizes), we often do not need aggressive length normalization, so b can be closer to 0.5 or even lower. 
  /// For mixed corpora with wildly varying lengths, 0.75–0.9 is more appropriate.
  /// </summary>
  public sealed class SimpleBm25
  {
    private readonly double _k1;
    private readonly double _b;

    private readonly List<Document> _documents = [];
    private readonly List<string[]> _tokensByDocument = [];
    private readonly Dictionary<int, Dictionary<string, int>> _termFrequencies = [];
    private readonly Dictionary<string, int> _documentFrequencies = new(StringComparer.OrdinalIgnoreCase);

    private double _averageDocumentLength;

    public SimpleBm25(double k1 = 1.5, double b = 0.75)
    {
      _k1 = k1;
      _b = b;
    }

    public void AddDocuments(IEnumerable<Document> documents)
    {
      ArgumentNullException.ThrowIfNull(documents);

      _documents.Clear();
      _tokensByDocument.Clear();
      _termFrequencies.Clear();
      _documentFrequencies.Clear();

      var docs = documents.ToList();
      _documents.AddRange(docs);

      for (int docIndex = 0; docIndex < docs.Count; docIndex++)
      {
        var tokens = Tokenize(docs[docIndex].Text);
        _tokensByDocument.Add(tokens);

        var tf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in tokens)
        {
          tf[token] = tf.TryGetValue(token, out var count) ? count + 1 : 1;
        }

        _termFrequencies[docIndex] = tf;

        foreach (var term in tf.Keys)
        {
          _documentFrequencies[term] = _documentFrequencies.TryGetValue(term, out var df) ? df + 1 : 1;
        }
      }

      _averageDocumentLength = _tokensByDocument.Count == 0
        ? 0
        : _tokensByDocument.Average(t => t.Length);
    }

    public IReadOnlyList<ScoredDocument> Search(string query, int top = 10)
    {
      if (_documents.Count == 0 || string.IsNullOrWhiteSpace(query))
      {
        return [];
      }

      var queryTerms = Tokenize(query)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

      var results = new List<ScoredDocument>();

      for (int docIndex = 0; docIndex < _documents.Count; docIndex++)
      {
        var score = ScoreDocument(docIndex, queryTerms);
        if (score > 0)
        {
          results.Add(new ScoredDocument(_documents[docIndex].Id, score));
        }
      }

      return [.. results
        .OrderByDescending(x => x.Score)
        .ThenBy(x => x.DocumentId, StringComparer.Ordinal)
        .Take(top)];
    }

    private double ScoreDocument(int docIndex, string[] queryTerms)
    {
      var documentLength = _tokensByDocument[docIndex].Length;
      var tf = _termFrequencies[docIndex];

      double score = 0;

      foreach (var term in queryTerms)
      {
        if (!tf.TryGetValue(term, out var frequency))
        {
          continue;
        }

        var idf = ComputeIdf(term);

        var numerator = frequency * (_k1 + 1);
        var denominator = frequency + _k1 * (1 - _b + _b * (documentLength / _averageDocumentLength));

        score += idf * (numerator / denominator);
      }

      return score;
    }

    private double ComputeIdf(string term)
    {
      _documentFrequencies.TryGetValue(term, out var df);

      var n = _documents.Count;
      return Math.Log(1 + ((n - df + 0.5) / (df + 0.5)));
    }

    private static string[] Tokenize(string text)
    {
      if (string.IsNullOrWhiteSpace(text))
      {
        return [];
      }

      return [.. Regex.Matches(text.ToLowerInvariant(), @"\b[\p{L}\p{N}]+\b").Select(m => m.Value)];
    }
  }
}
