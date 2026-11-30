using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaReadApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSrsExampleSentences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "SrsAutoCaptureExampleSentence",
                table: "UserSettings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "SrsExampleSentenceDisplay",
                table: "UserSettings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ExampleSentenceDisplay",
                table: "SrsDeckSettings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExampleSentenceDisabled",
                table: "SrsCardReviews",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SelectedExamplePhraseId",
                table: "SrsCardReviews",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SrsCardReviews_SelectedExamplePhraseId",
                table: "SrsCardReviews",
                column: "SelectedExamplePhraseId");

            migrationBuilder.AddForeignKey(
                name: "FK_SrsCardReviews_SrsPhrases_SelectedExamplePhraseId",
                table: "SrsCardReviews",
                column: "SelectedExamplePhraseId",
                principalTable: "SrsPhrases",
                principalColumn: "SrsPhraseId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SrsCardReviews_SrsPhrases_SelectedExamplePhraseId",
                table: "SrsCardReviews");

            migrationBuilder.DropIndex(
                name: "IX_SrsCardReviews_SelectedExamplePhraseId",
                table: "SrsCardReviews");

            migrationBuilder.DropColumn(
                name: "SrsAutoCaptureExampleSentence",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "SrsExampleSentenceDisplay",
                table: "UserSettings");

            migrationBuilder.DropColumn(
                name: "ExampleSentenceDisplay",
                table: "SrsDeckSettings");

            migrationBuilder.DropColumn(
                name: "ExampleSentenceDisabled",
                table: "SrsCardReviews");

            migrationBuilder.DropColumn(
                name: "SelectedExamplePhraseId",
                table: "SrsCardReviews");
        }
    }
}
