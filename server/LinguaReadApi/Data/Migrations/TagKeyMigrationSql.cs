namespace LinguaReadApi.Data.Migrations;

internal static class TagKeyMigrationSql
{
    // .NET invariant casing preserves U+0130 and lowercases ASCII I even in Turkish locales.
    // Split around U+0130 so PostgreSQL's lowercase conversion preserves those distinctions.
    internal const string NormalizedName = """
        (SELECT string_agg(lower(replace(piece, 'I', 'i')), U&'\0130' ORDER BY piece_number)
         FROM regexp_split_to_table(
             regexp_replace(tag."Name", '^[[:space:]]+|[[:space:]]+$', '', 'g'), U&'\0130')
         WITH ORDINALITY AS parts(piece, piece_number))
        """;
}
