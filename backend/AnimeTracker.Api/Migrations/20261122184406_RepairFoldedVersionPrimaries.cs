using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnimeTracker.Api.Migrations
{
    /// <summary>One-time repair of stored memberships, data only
    /// (fix-series-links-followed-breaks-and-settings-dot design.md D4). It
    /// clears what the builder's old rules left behind: a fold still marked
    /// primary after the anime's own series was built (Ranma ½ 2024 S1-S3 in
    /// the 1989 series, BanG Dream!), and folds made from rows that were never
    /// fetched. Each statement is idempotent: a second run changes 0 rows.
    /// The repaired rows are also valid under the old code, so Down does
    /// nothing.</summary>
    public partial class RepairFoldedVersionPrimaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. A fold of an anime that is Core in another series: that series
            // is its home, so this tile opens it and is never primary (D1).
            migrationBuilder.Sql("""
                UPDATE "SeriesMembers" AS f
                SET "MembershipKind" = 'NeighbourTelling', "IsPrimary" = FALSE
                WHERE f."MembershipKind" = 'FoldedVersion'
                  AND EXISTS (
                      SELECT 1 FROM "SeriesMembers" AS c
                      WHERE c."AnimeId" = f."AnimeId" AND c."SeriesId" <> f."SeriesId" AND c."MembershipKind" = 'Core');
                """);

            // 2. A fold of an anime that a stored story relation names, at either
            // end, whichever row stores it: it has a story of its own (D2).
            migrationBuilder.Sql("""
                UPDATE "SeriesMembers" AS f
                SET "MembershipKind" = 'NeighbourTelling', "IsPrimary" = FALSE
                WHERE f."MembershipKind" = 'FoldedVersion'
                  AND EXISTS (
                      SELECT 1 FROM "AnimeRelatedAnime" AS r
                      WHERE (r."AnimeId" = f."AnimeId" OR r."RelatedAnimeId" = f."AnimeId")
                        AND r."RelationType" IN ('sequel', 'prequel', 'side_story', 'parent_story', 'summary', 'full_story', 'spin_off'));
                """);

            // 3. A fold made from a lean row (the anime's row holds no relations
            // at all): provisional, so never primary; the kind stays (D2).
            migrationBuilder.Sql("""
                UPDATE "SeriesMembers" AS f
                SET "IsPrimary" = FALSE
                WHERE f."MembershipKind" = 'FoldedVersion'
                  AND f."IsPrimary"
                  AND NOT EXISTS (SELECT 1 FROM "AnimeRelatedAnime" AS r WHERE r."AnimeId" = f."AnimeId");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
