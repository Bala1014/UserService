using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Racinglazing.User.Infrastructure.Persistence;

#nullable disable

namespace Racinglazing.User.Infrastructure.Persistence.Migrations;

[DbContext(typeof(UserDbContext))]
[Migration("20261228130000_AddAvatarPreferences")]
public class AddAvatarPreferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "avatar_mode", table: "users", type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "pattern");
        migrationBuilder.AddColumn<string>(name: "avatar_storage_key", table: "users", type: "character varying(512)", maxLength: 512, nullable: true);
        migrationBuilder.AddColumn<string>(name: "avatar_style", table: "users", type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "checkered");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "avatar_mode", table: "users");
        migrationBuilder.DropColumn(name: "avatar_storage_key", table: "users");
        migrationBuilder.DropColumn(name: "avatar_style", table: "users");
    }
}
