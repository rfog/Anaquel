namespace Anaquel.Feeds;

public sealed class FeedEntry
{
    public FeedEntry(string id, string title, string link, DateTimeOffset? published, string author, string contentHtml, string sourceName)
    {
        Id = id;
        Title = title;
        Link = link;
        Published = published;
        Author = author;
        ContentHtml = contentHtml;
        SourceName = sourceName;
    }

    public string Id { get; }
    public string Title { get; }
    public string Link { get; }
    public DateTimeOffset? Published { get; }
    public string Author { get; }
    public string ContentHtml { get; }
    public string SourceName { get; }

    /// <summary>The same entry with other content (the full article instead of the feed's summary).</summary>
    public FeedEntry WithContent(string contentHtml) => new FeedEntry(Id, Title, Link, Published, Author, contentHtml, SourceName);

    public FeedEntry WithTitleAndContent(string title, string contentHtml) => new FeedEntry(Id, title, Link, Published, Author, contentHtml, SourceName);

    public FeedEntry WithLink(string link) => new FeedEntry(Id, Title, link, Published, Author, ContentHtml, SourceName);
}

public sealed class FeedSource
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}
