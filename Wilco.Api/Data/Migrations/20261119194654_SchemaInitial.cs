using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SchemaInitial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:ci", "und-u-ks-level2,und-u-ks-level2,icu,False");

            migrationBuilder.CreateTable(
                name: "admin_revocation_links",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    request_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    admin_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_revocation_links", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "admin_revocations",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    assignment_id = table.Column<long>(type: "bigint", nullable: false),
                    gesture = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: true),
                    loser_names = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    gainer_names = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    principal_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    principal_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    principal_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    profile = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scope_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    scope_label = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    requested_by_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requested_by_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    from_break_glass = table.Column<bool>(type: "boolean", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_by_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_revocations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ai_conversations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    datacenter_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    target_datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    target_vm_id = table.Column<int>(type: "integer", nullable: true),
                    target_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    target_node = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    sent = table.Column<string>(type: "text", nullable: false),
                    full_log = table.Column<string>(type: "text", nullable: true),
                    actions = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    rounds = table.Column<string>(type: "text", nullable: false),
                    retries = table.Column<int>(type: "integer", nullable: false),
                    gesture = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    gesture_outcome = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_conversations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "api_token_mandates",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    token_id = table.Column<long>(type: "bigint", nullable: false),
                    gestures = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    group_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    giver_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    giver_login = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    giver_access_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    fall = table.Column<int>(type: "integer", nullable: true),
                    fall_what = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    uses = table.Column<int>(type: "integer", nullable: false),
                    last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_api_token_mandates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "api_tokens",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    owner_login = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    owner_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hint = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    roles = table.Column<string>(type: "text", nullable: false),
                    groups = table.Column<string>(type: "text", nullable: false),
                    scope = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    allowed_ips = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    perimeter = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    calls = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_api_tokens", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "app_packages",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    manifest = table.Column<string>(type: "text", nullable: false),
                    withdrawn = table.Column<bool>(type: "boolean", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    added_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_app_packages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "app_settings",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    value = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_app_settings", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "audit_issues_taches",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    upid = table.Column<string>(type: "text", nullable: false),
                    success = table.Column<bool>(type: "boolean", nullable: false),
                    task_status = table.Column<string>(type: "text", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: true),
                    previous_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    hash = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_issues_taches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "audit_log",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    user_id = table.Column<string>(type: "text", nullable: false),
                    user_email = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    entity_type = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<string>(type: "text", nullable: false),
                    entity_name = table.Column<string>(type: "text", nullable: true),
                    datacenter_id = table.Column<string>(type: "text", nullable: true),
                    datacenter_name = table.Column<string>(type: "text", nullable: true),
                    details = table.Column<string>(type: "text", nullable: true),
                    detail_parts = table.Column<string>(type: "text", nullable: true),
                    success = table.Column<bool>(type: "boolean", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    ip_address = table.Column<string>(type: "text", nullable: true),
                    correlation_id = table.Column<string>(type: "text", nullable: true),
                    upid = table.Column<string>(type: "text", nullable: true),
                    task_status = table.Column<string>(type: "text", nullable: true),
                    operation_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    operation_short = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true, computedColumnSql: "split_part(operation_number, '.', 2)", stored: true),
                    origin = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    previous_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    hash = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "availability_spans",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    subject = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_availability_spans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "backup_coverage_days",
                columns: table => new
                {
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    state = table.Column<int>(type: "integer", nullable: false),
                    last_backup = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backup_coverage_days", x => new { x.day, x.datacenter_id, x.vm_id });
                });

            migrationBuilder.CreateTable(
                name: "backup_mails",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scheduled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    run_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backup_mails", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "backup_pauses",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    maintenance_job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    paused_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backup_pauses", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bell_posts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    family = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    kind = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    scope_id = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    texts = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    link = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    tone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bell_posts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bell_preferences",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    muted = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bell_preferences", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "bell_reads",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    family = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bell_reads", x => new { x.owner_id, x.key });
                });

            migrationBuilder.CreateTable(
                name: "brand_assets",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    content_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_brand_assets", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "client_app_installs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    client_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    machine = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    package_id = table.Column<long>(type: "bigint", nullable: false),
                    package = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    secrets = table.Column<string>(type: "text", nullable: true),
                    success = table.Column<bool>(type: "boolean", nullable: false),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_app_installs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "client_directory_accounts",
                columns: table => new
                {
                    client_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    group_id = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    account_id = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: true),
                    email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    role = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_directory_accounts", x => x.client_code);
                });

            migrationBuilder.CreateTable(
                name: "client_directory_groups",
                columns: table => new
                {
                    group_id = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    group_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    role = table.Column<int>(type: "integer", nullable: false),
                    scope_type = table.Column<int>(type: "integer", nullable: false),
                    scope_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_directory_groups", x => x.group_id);
                });

            migrationBuilder.CreateTable(
                name: "client_operations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    project_id = table.Column<int>(type: "integer", nullable: false),
                    template_id = table.Column<int>(type: "integer", nullable: false),
                    template_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    capability = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    parameters_json = table.Column<string>(type: "jsonb", nullable: false),
                    confirmation = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_operations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "client_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    client_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    client_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    operation_id = table.Column<int>(type: "integer", nullable: true),
                    label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    capability = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    project_id = table.Column<int>(type: "integer", nullable: false),
                    template_id = table.Column<int>(type: "integer", nullable: false),
                    task_id = table.Column<int>(type: "integer", nullable: false),
                    environment_id = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    user_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    values_json = table.Column<string>(type: "jsonb", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    operation_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "client_service_days",
                columns: table => new
                {
                    client_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    monitor_id = table.Column<int>(type: "integer", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    uptime = table.Column<double>(type: "double precision", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_service_days", x => new { x.client_code, x.monitor_id, x.day });
                });

            migrationBuilder.CreateTable(
                name: "client_service_months",
                columns: table => new
                {
                    client_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    monitor_id = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    sum = table.Column<double>(type: "double precision", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_service_months", x => new { x.client_code, x.monitor_id, x.month });
                });

            migrationBuilder.CreateTable(
                name: "clients",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false, collation: "ci"),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    pool = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    semaphore_project_id = table.Column<int>(type: "integer", nullable: true),
                    semaphore_environment_id = table.Column<int>(type: "integer", nullable: true),
                    semaphore_environment_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    guacamole_group = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    uptime_filter = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    app_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    cc = table.Column<int>(type: "integer", nullable: true),
                    workspace = table.Column<string>(type: "character varying(90)", maxLength: 90, nullable: true),
                    contact = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    maintenance_window = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    destroyed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    destroyed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_clients", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "cloud_init_keys",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    line = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    @default = table.Column<bool>(name: "default", type: "boolean", nullable: false),
                    added_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cloud_init_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "dashboard_layouts",
                columns: table => new
                {
                    owner_kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    board = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    widgets_json = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dashboard_layouts", x => new { x.owner_kind, x.owner_id, x.board });
                });

            migrationBuilder.CreateTable(
                name: "debian_tracker",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    @fixed = table.Column<string>(name: "fixed", type: "character varying(128)", maxLength: 128, nullable: true),
                    urgency = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    no_dsa = table.Column<bool>(type: "boolean", nullable: false),
                    no_dsa_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    backports = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_debian_tracker", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "docker_key",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    private_key = table.Column<string>(type: "text", nullable: false),
                    public_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_docker_key", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "endoflife_products",
                columns: table => new
                {
                    product = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    json = table.Column<string>(type: "text", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_endoflife_products", x => x.product);
                });

            migrationBuilder.CreateTable(
                name: "endpoints",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, collation: "ci"),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    api_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    token_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    token_secret = table.Column<string>(type: "text", nullable: false),
                    verify_tls = table.Column<bool>(type: "boolean", nullable: false),
                    tls_fingerprint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    protection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    fallback_urls = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    tls_ca_certificate = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    backup_storage = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    backup_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    backup_compression = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    ram_warning_percent = table.Column<int>(type: "integer", nullable: true),
                    ram_critical_percent = table.Column<int>(type: "integer", nullable: true),
                    number = table.Column<int>(type: "integer", nullable: false),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_endpoints", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "evacuations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    datacenter_id = table.Column<string>(type: "text", nullable: false),
                    source_node = table.Column<string>(type: "text", nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    target_node = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: false),
                    returned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    vm_name = table.Column<string>(type: "text", nullable: true),
                    vm_created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evacuations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "exploit_feeds",
                columns: table => new
                {
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    json = table.Column<string>(type: "text", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exploit_feeds", x => x.source);
                });

            migrationBuilder.CreateTable(
                name: "external_people",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    login = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    group_keys = table.Column<List<string>>(type: "text[]", nullable: false),
                    group_names = table.Column<List<string>>(type: "text[]", nullable: false),
                    app_roles = table.Column<List<string>>(type: "text[]", nullable: false),
                    first_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_external_people", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "firewall_profile_applications",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    target_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    target_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: true),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    profile_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    applied_version = table.Column<int>(type: "integer", nullable: false),
                    values_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    applied_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_firewall_profile_applications", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "firewall_profiles",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    builtin_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    policy_in = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    policy_out = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    enable_firewall = table.Column<bool>(type: "boolean", nullable: false),
                    rules_json = table.Column<string>(type: "character varying(64000)", maxLength: 64000, nullable: false),
                    variables_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_firewall_profiles", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "groups",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false, collation: "ci"),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    entra_group_id = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_groups", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "guest_links",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    from_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    from_container = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    to_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    to_container = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<int>(type: "integer", nullable: false),
                    source_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    database = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    nat_port = table.Column<int>(type: "integer", nullable: true),
                    first_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_links", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "guest_os",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    eol_product = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    eol_cycle = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    uuid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_os", x => new { x.datacenter_id, x.vm_id });
                });

            migrationBuilder.CreateTable(
                name: "ha_put_backs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    options_json = table.Column<string>(type: "text", nullable: false),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ha_put_backs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "health_decisions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    check_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    alert_key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    section_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    section_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    title = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    items = table.Column<List<string>>(type: "text[]", nullable: false),
                    reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    end_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    end_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_health_decisions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "health_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    is_full = table.Column<bool>(type: "boolean", nullable: false),
                    targets_json = table.Column<string>(type: "jsonb", nullable: true),
                    total = table.Column<int>(type: "integer", nullable: false),
                    critical = table.Column<int>(type: "integer", nullable: false),
                    warnings = table.Column<int>(type: "integer", nullable: false),
                    infos = table.Column<int>(type: "integer", nullable: false),
                    errors = table.Column<int>(type: "integer", nullable: false),
                    sections_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_health_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "helper_script_catalog",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    scripts_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_helper_script_catalog", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "integrations",
                columns: table => new
                {
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: true),
                    username = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    secret = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    options = table.Column<string>(type: "jsonb", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    last_test_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_test_success = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integrations", x => x.type);
                });

            migrationBuilder.CreateTable(
                name: "iso_sources",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vol_id = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    checksum = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    downloaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_iso_sources", x => new { x.datacenter_id, x.vol_id });
                });

            migrationBuilder.CreateTable(
                name: "jobs",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tool = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    datacenter_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    requested_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requested_by_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    parallelism = table.Column<int>(type: "integer", nullable: false),
                    origin = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    operation_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    operation_short = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true, computedColumnSql: "split_part(operation_number, '.', 2)", stored: true),
                    resumed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    resumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resume_data = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    texts = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_environments",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    owner_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    model_id = table.Column<long>(type: "bigint", nullable: true),
                    model_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    auto_shutdown = table.Column<bool>(type: "boolean", nullable: false),
                    nightly_reset = table.Column<bool>(type: "boolean", nullable: false),
                    clean_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    memory_mb = table.Column<long>(type: "bigint", nullable: false),
                    last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    job_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    last_auto_shutdown_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_nightly_reset_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    extensions = table.Column<int>(type: "integer", nullable: false),
                    vlan_tag = table.Column<int>(type: "integer", nullable: true),
                    owner_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reminder_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expired_notice_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deletion_notice_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notice = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    app_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_environments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_extension_requests",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    environment_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    environment_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    owner_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requester_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    requester_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requester_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    response = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ticket_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ticket_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_extension_requests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_models",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false, collation: "ci"),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    vms_json = table.Column<string>(type: "jsonb", nullable: false),
                    profiles = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_models", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_quotas",
                columns: table => new
                {
                    profile = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    max_environments = table.Column<int>(type: "integer", nullable: false),
                    max_memory_mb = table.Column<long>(type: "bigint", nullable: false),
                    max_days = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_quotas", x => x.profile);
                });

            migrationBuilder.CreateTable(
                name: "labo_settings",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pool = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    storage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    bridge = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    vlan_tag = table.Column<int>(type: "integer", nullable: true),
                    linked_clone = table.Column<bool>(type: "boolean", nullable: false),
                    shutdown_hour = table.Column<int>(type: "integer", nullable: false),
                    nightly_reset_hour = table.Column<int>(type: "integer", nullable: false),
                    reminder_days = table.Column<int>(type: "integer", nullable: false),
                    grace_days = table.Column<int>(type: "integer", nullable: false),
                    admin_user = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cluster_ram_max_percent = table.Column<int>(type: "integer", nullable: false),
                    node_ram_max_percent = table.Column<int>(type: "integer", nullable: false),
                    labo_ram_max_gb = table.Column<int>(type: "integer", nullable: false),
                    lifetime_days = table.Column<int>(type: "integer", nullable: false),
                    extension_days = table.Column<int>(type: "integer", nullable: false),
                    max_extensions = table.Column<int>(type: "integer", nullable: false),
                    snapshot_with_ram = table.Column<bool>(type: "boolean", nullable: false),
                    reminder_teams = table.Column<bool>(type: "boolean", nullable: false),
                    vlan_per_environment = table.Column<bool>(type: "boolean", nullable: false),
                    vlan_range_start = table.Column<int>(type: "integer", nullable: true),
                    vlan_range_end = table.Column<int>(type: "integer", nullable: true),
                    guacamole_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    guacamole_group = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_ssh_keys",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    line = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_ssh_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_template_access",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    template_vm_id = table.Column<int>(type: "integer", nullable: false),
                    principal_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    principal_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_template_access", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "labo_templates",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    added_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "log_alert_firings",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    alert_id = table.Column<int>(type: "integer", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false),
                    sources = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_log_alert_firings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "log_alerts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    pattern = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_regex = table.Column<bool>(type: "boolean", nullable: false),
                    sources = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    levels = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    threshold = table.Column<int>(type: "integer", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    severity = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    systems = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_fired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_log_alerts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_shutdowns",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    restarted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_shutdowns", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "msrc_documents",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    released = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revised = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    json = table.Column<string>(type: "text", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_msrc_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "network_devices",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_devices", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "network_firewalls",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    gateway_ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    address = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: true),
                    username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    secret = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    skip_tls_verification = table.Column<bool>(type: "boolean", nullable: false),
                    host_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    host_key_pinned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_firewalls", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "network_tunnels",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    endpoint_a = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    endpoint_b = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    networks_a = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    networks_b = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_tunnels", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "network_unifi_controllers",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    url = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    site = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    api_key = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    skip_tls_verification = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_unifi_controllers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "node_ssh_key",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    private_key = table.Column<string>(type: "text", nullable: false),
                    public_key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_node_ssh_key", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "notification_choices",
                columns: table => new
                {
                    is_profile = table.Column<bool>(type: "boolean", nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    family = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    route = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_choices", x => new { x.is_profile, x.owner_id, x.family, x.route });
                });

            migrationBuilder.CreateTable(
                name: "notification_destinations",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    route = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    format = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    teams_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_test_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_test_success = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_destinations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "notification_rules",
                columns: table => new
                {
                    event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    health = table.Column<bool>(type: "boolean", nullable: false),
                    report = table.Column<bool>(type: "boolean", nullable: false),
                    immediate = table.Column<bool>(type: "boolean", nullable: false),
                    systems = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    webhooks = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false, defaultValue: ""),
                    threshold = table.Column<int>(type: "integer", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_rules", x => x.event_id);
                });

            migrationBuilder.CreateTable(
                name: "notification_silences",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    set_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_silences", x => x.datacenter_id);
                });

            migrationBuilder.CreateTable(
                name: "notification_states",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    event_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    first_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_states", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "notifications",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    recipient = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    reference_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    entity_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    link = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    author_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    author_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notifications", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "object_groups",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_object_groups", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "operation_counters",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_operation_counters", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "osv_queries",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    ids = table.Column<string>(type: "text", nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_osv_queries", x => x.key);
                });

            migrationBuilder.CreateTable(
                name: "osv_vulnerabilities",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    cve = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    score = table.Column<double>(type: "double precision", nullable: true),
                    rating = table.Column<int>(type: "integer", nullable: false),
                    summary = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    upstream = table.Column<string>(type: "text", nullable: false),
                    modified = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    details = table.Column<string>(type: "text", nullable: true),
                    @fixed = table.Column<string>(name: "fixed", type: "text", nullable: true),
                    published = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_osv_vulnerabilities", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partners",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pool = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partners", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "passkey_job_scopes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    user_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    proof_json = table.Column<string>(type: "text", nullable: false),
                    runs = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_passkey_job_scopes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "passkey_remote_revocations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    connector_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scope_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_passkey_remote_revocations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "pbs_restore_tests",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    datacenter_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    server_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    store = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    @namespace = table.Column<string>(name: "namespace", type: "character varying(256)", maxLength: 256, nullable: false),
                    backup_type = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    backup_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    backup_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    temp_vm_id = table.Column<int>(type: "integer", nullable: false),
                    temp_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    cleaned = table.Column<bool>(type: "boolean", nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pbs_restore_tests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "probe_client_alerts",
                columns: table => new
                {
                    client_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    teams = table.Column<bool>(type: "boolean", nullable: false),
                    email_to = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    webhook = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_probe_client_alerts", x => x.client_code);
                });

            migrationBuilder.CreateTable(
                name: "probes",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    client_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    vm_id = table.Column<int>(type: "integer", nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    target = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    conditions = table.Column<string>(type: "text", nullable: false),
                    interval_seconds = table.Column<int>(type: "integer", nullable: false),
                    alert_after_failures = table.Column<int>(type: "integer", nullable: false),
                    options = table.Column<string>(type: "text", nullable: false),
                    paused = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_probes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "qemu_disks_away",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    disk = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    storage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    temporary = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_qemu_disks_away", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ram_reclaim_inflations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    memory_mb = table.Column<long>(type: "bigint", nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ram_reclaim_inflations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "relocations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    source_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    source_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    target_vm_id = table.Column<int>(type: "integer", nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    type = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    destination_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    destination_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    destination_node = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    new_ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    new_network = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    new_gateway = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    manual_ip = table.Column<bool>(type: "boolean", nullable: false),
                    interrupted = table.Column<bool>(type: "boolean", nullable: false),
                    reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminder_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminder_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    kept_on_source = table.Column<bool>(type: "boolean", nullable: false),
                    kept_bytes = table.Column<long>(type: "bigint", nullable: false),
                    kept_storage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_relocations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "report_layouts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    json = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_layouts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "report_mail_sends",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    slot = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    figures = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_mail_sends", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "report_runs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    datacenter_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reads = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    summary = table.Column<string>(type: "text", nullable: false),
                    snapshot = table.Column<string>(type: "text", nullable: true),
                    error = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reverse_proxies",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    address = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: true),
                    username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    secret = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    config_path = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    note = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    skip_tls_verification = table.Column<bool>(type: "boolean", nullable: false),
                    host_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    host_key_pinned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reverse_proxies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "role_assignments",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    principal_type = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    principal_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    profile = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    scope_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    scope_label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_assignments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roles",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false, collation: "ci"),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    functions = table.Column<List<string>>(type: "text[]", nullable: false),
                    built_in = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_roles", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "server_classes",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    environment = table.Column<int>(type: "integer", nullable: true),
                    role = table.Column<int>(type: "integer", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_server_classes", x => new { x.datacenter_id, x.vm_id });
                });

            migrationBuilder.CreateTable(
                name: "signin_directory",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    server = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    backup_server = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    bind_user = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    password = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    base_dn = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    login_with = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_filter = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    trusted_certificates = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    last_test_ok = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    people_count = table.Column<int>(type: "integer", nullable: true),
                    group_count = table.Column<int>(type: "integer", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signin_directory", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "signin_providers",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    button_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tenant = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    issuer = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    client_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    secret = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    secret_expires_on = table.Column<DateOnly>(type: "date", nullable: true),
                    scopes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    groups_claim = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    last_test_ok = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    graph_granted = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    return_path = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signin_providers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "themes",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    manifest = table.Column<string>(type: "text", nullable: false),
                    archive = table.Column<byte[]>(type: "bytea", nullable: false),
                    version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    imported_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_themes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "token_arming_requests",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    token_id = table.Column<long>(type: "bigint", nullable: false),
                    token_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    owner_login = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    owner_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    datacenter_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    target_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Datacenter"),
                    target_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    target_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    gestures = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    vm_ids = table.Column<string>(type: "character varying(1100)", maxLength: 1100, nullable: false),
                    vm_names = table.Column<string>(type: "character varying(6500)", maxLength: 6500, nullable: false),
                    target_node = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: true),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    ip_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    operation_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    granted_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_token_arming_requests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "trash_items",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    detail = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    snapshot = table.Column<string>(type: "text", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    deleted_by_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trash_items", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "usage_snapshots",
                columns: table => new
                {
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    taken_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    data_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_usage_snapshots", x => x.day);
                });

            migrationBuilder.CreateTable(
                name: "user_bulk_bars",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    position = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_bulk_bars", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "user_display_scales",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    scale = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_display_scales", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "user_languages",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    language = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_languages", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "user_live_windows",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_live_windows", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "user_snapshot_before_updates",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_snapshot_before_updates", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "user_themes",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    theme_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_themes", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "user_tile_styles",
                columns: table => new
                {
                    owner_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    style = table.Column<int>(type: "integer", nullable: false),
                    show_details = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_tile_styles", x => x.owner_id);
                });

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    login = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, collation: "ci"),
                    display_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    password_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    must_change_password = table.Column<bool>(type: "boolean", nullable: false),
                    password_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    email_verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    break_glass = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vulnerability_findings",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    guest_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    vulnerability_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    cve = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    package = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    version = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    severity = table.Column<int>(type: "integer", nullable: false),
                    score = table.Column<double>(type: "double precision", nullable: true),
                    first_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fixed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vulnerability_findings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vulnerability_mutes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    value = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    review_on = table.Column<DateOnly>(type: "date", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vulnerability_mutes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vulnerability_sources",
                columns: table => new
                {
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    last_success = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vulnerability_sources", x => x.source);
                });

            migrationBuilder.CreateTable(
                name: "vulnerability_waits",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    vulnerability_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    package = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fix_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    fix_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vulnerability_waits", x => new { x.datacenter_id, x.vm_id, x.vulnerability_id, x.package });
                });

            migrationBuilder.CreateTable(
                name: "walls",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    is_main = table.Column<bool>(type: "boolean", nullable: false),
                    refresh_seconds = table.Column<int>(type: "integer", nullable: true),
                    force_dark = table.Column<bool>(type: "boolean", nullable: false),
                    blocks_json = table.Column<string>(type: "jsonb", nullable: false),
                    grid_columns = table.Column<int>(type: "integer", nullable: false, defaultValue: 12),
                    pages_json = table.Column<string>(type: "jsonb", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_by_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_walls", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "web_certificate",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    self_signed = table.Column<bool>(type: "boolean", nullable: false),
                    subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    issuer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    not_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_certificate", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "webhooks",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    url = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    host = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    secret = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    last_test_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_test_success = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webhooks", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "action_schedules",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    vm_ids_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    targets_set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    target_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    node_names_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    target_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    pbs_armed = table.Column<bool>(type: "boolean", nullable: false),
                    steps_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    when_json = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    next_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    last_message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    stopped_by_departure = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    last_job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    protection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    user_roles_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    access_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_action_schedules", x => x.id);
                    table.ForeignKey(
                        name: "fk_action_schedules_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "archived_tasks",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    endpoint_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    upid = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false, collation: "C"),
                    node = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    vm_id = table.Column<int>(type: "integer", nullable: true),
                    target_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    proxmox_user = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    exit_status = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_archived_tasks", x => x.id);
                    table.ForeignKey(
                        name: "fk_archived_tasks_endpoints_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "cluster_power_offs",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    stopped_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    guests = table.Column<string>(type: "text", nullable: false),
                    ceph_flags = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ha_disarmed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cluster_power_offs", x => x.datacenter_id);
                    table.ForeignKey(
                        name: "fk_cluster_power_offs_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "docker_composes",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    stack = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    compose_file = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    compose = table.Column<string>(type: "text", nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    applied_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_docker_composes", x => new { x.datacenter_id, x.vm_id, x.stack });
                    table.ForeignKey(
                        name: "fk_docker_composes_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "docker_hosts",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    address = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false),
                    user = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    stacks_dir = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    host_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_docker_hosts", x => new { x.datacenter_id, x.vm_id });
                    table.ForeignKey(
                        name: "fk_docker_hosts_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "docker_previous_images",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    stack = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    service = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    image = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    image_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    digest = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    saved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    saved_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_docker_previous_images", x => new { x.datacenter_id, x.vm_id, x.stack, x.service });
                    table.ForeignKey(
                        name: "fk_docker_previous_images_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "guest_service_ports",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    port = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    first_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    gone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_service_ports", x => new { x.datacenter_id, x.vm_id, x.port });
                    table.ForeignKey(
                        name: "fk_guest_service_ports_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "load_cpu_targets",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    cores = table.Column<int>(type: "integer", nullable: false),
                    threads = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_load_cpu_targets", x => new { x.datacenter_id, x.node });
                    table.ForeignKey(
                        name: "fk_load_cpu_targets_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "load_references",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    saved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    saved_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    timeframe = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    cf = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    snapshot = table.Column<string>(type: "character varying(65536)", maxLength: 65536, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_load_references", x => x.id);
                    table.ForeignKey(
                        name: "fk_load_references_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "network_vlans",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tag = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_vlans", x => new { x.datacenter_id, x.tag });
                    table.ForeignKey(
                        name: "fk_network_vlans_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "node_consoles",
                columns: table => new
                {
                    endpoint_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_node_consoles", x => new { x.endpoint_id, x.node });
                    table.ForeignKey(
                        name: "fk_node_consoles_endpoints_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "node_management_cards",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    address = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    password = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    certificate_fingerprint = table.Column<string>(type: "character varying(95)", maxLength: 95, nullable: true),
                    certificate_pinned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    presented_fingerprint = table.Column<string>(type: "character varying(95)", maxLength: 95, nullable: true),
                    presented_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_node_management_cards", x => new { x.datacenter_id, x.node });
                    table.ForeignKey(
                        name: "fk_node_management_cards_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "node_preferences",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    governor = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    remove_subscription_nag = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_node_preferences", x => new { x.datacenter_id, x.node });
                    table.ForeignKey(
                        name: "fk_node_preferences_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "node_ssh_hosts",
                columns: table => new
                {
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    address = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    pinned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    script_version = table.Column<int>(type: "integer", nullable: true),
                    script_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_node_ssh_hosts", x => new { x.datacenter_id, x.node });
                    table.ForeignKey(
                        name: "fk_node_ssh_hosts_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "scheduled_maintenances",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    request_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    protection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    user_roles_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    access_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scheduled_maintenances", x => x.id);
                    table.ForeignKey(
                        name: "fk_scheduled_maintenances_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "snapshot_expiries",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    datacenter_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    vm_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    vm_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    snapshot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    hours = table.Column<int>(type: "integer", nullable: true),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    detail = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    protection = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    user_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    user_roles_json = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    access_json = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_snapshot_expiries", x => x.id);
                    table.ForeignKey(
                        name: "fk_snapshot_expiries_endpoints_datacenter_id",
                        column: x => x.datacenter_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "task_archive_cursors",
                columns: table => new
                {
                    endpoint_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    node = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    since = table.Column<long>(type: "bigint", nullable: true),
                    oldest = table.Column<long>(type: "bigint", nullable: true),
                    backfill_done = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_task_archive_cursors", x => new { x.endpoint_id, x.node });
                    table.ForeignKey(
                        name: "fk_task_archive_cursors_endpoints_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "web_links",
                columns: table => new
                {
                    endpoint_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    generated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    targets_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_links", x => x.endpoint_id);
                    table.ForeignKey(
                        name: "fk_web_links_endpoints_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "evacuation_disks",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    evacuation_id = table.Column<long>(type: "bigint", nullable: false),
                    disk = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    storage = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evacuation_disks", x => x.id);
                    table.ForeignKey(
                        name: "fk_evacuation_disks_evacuations_evacuation_id",
                        column: x => x.evacuation_id,
                        principalTable: "evacuations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "job_phases",
                columns: table => new
                {
                    job_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    index = table.Column<int>(type: "integer", nullable: false),
                    label = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    group = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    parallelism = table.Column<int>(type: "integer", nullable: false),
                    blocking = table.Column<bool>(type: "boolean", nullable: false),
                    planned = table.Column<bool>(type: "boolean", nullable: false),
                    awaiting_decision = table.Column<bool>(type: "boolean", nullable: false),
                    continued_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    texts = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_phases", x => new { x.job_id, x.index });
                    table.ForeignKey(
                        name: "fk_job_phases_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "job_step_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    job_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    index = table.Column<int>(type: "integer", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    upid = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_step_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_job_step_events_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "job_step_outputs",
                columns: table => new
                {
                    job_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    index = table.Column<int>(type: "integer", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_step_outputs", x => new { x.job_id, x.index });
                    table.ForeignKey(
                        name: "fk_job_step_outputs_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "job_steps",
                columns: table => new
                {
                    job_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    index = table.Column<int>(type: "integer", nullable: false),
                    label = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    upid = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    phase = table.Column<int>(type: "integer", nullable: false),
                    manual = table.Column<string>(type: "text", nullable: true),
                    has_output = table.Column<bool>(type: "boolean", nullable: false),
                    texts = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_steps", x => new { x.job_id, x.index });
                    table.ForeignKey(
                        name: "fk_job_steps_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "labo_vms",
                columns: table => new
                {
                    environment_id = table.Column<string>(type: "character varying(40)", nullable: false),
                    vm_id = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    role = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    template_vm_id = table.Column<int>(type: "integer", nullable: false),
                    index = table.Column<int>(type: "integer", nullable: false),
                    password_encrypted = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ssh_user = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    guacamole_connection_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    guacamole_host = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    guacamole_user = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labo_vms", x => new { x.environment_id, x.vm_id });
                    table.ForeignKey(
                        name: "fk_labo_vms_labo_environments_environment_id",
                        column: x => x.environment_id,
                        principalTable: "labo_environments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "object_group_members",
                columns: table => new
                {
                    group_id = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    member_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_object_group_members", x => new { x.group_id, x.type, x.member_id });
                    table.ForeignKey(
                        name: "fk_object_group_members_object_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "object_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "client_partners",
                columns: table => new
                {
                    client_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    partner_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    attached_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attached_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_partners", x => x.client_code);
                    table.ForeignKey(
                        name: "fk_client_partners_partners_partner_code",
                        column: x => x.partner_code,
                        principalTable: "partners",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "report_run_items",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    run_id = table.Column<long>(type: "bigint", nullable: false),
                    key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_run_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_report_run_items_report_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "report_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "email_verifications",
                columns: table => new
                {
                    user_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_verifications", x => x.user_id);
                    table.ForeignKey(
                        name: "fk_email_verifications_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "group_members",
                columns: table => new
                {
                    group_id = table.Column<string>(type: "character varying(40)", nullable: false),
                    user_id = table.Column<string>(type: "character varying(40)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_members", x => new { x.group_id, x.user_id });
                    table.ForeignKey(
                        name: "fk_group_members_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_group_members_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "wall_links",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    wall_id = table.Column<int>(type: "integer", nullable: false),
                    label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hint = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_by_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_roles = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    datacenter_ids = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wall_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_wall_links_walls_wall_id",
                        column: x => x.wall_id,
                        principalTable: "walls",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "action_schedule_runs",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    schedule_id = table.Column<int>(type: "integer", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ran_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    job_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_action_schedule_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_action_schedule_runs_action_schedules_schedule_id",
                        column: x => x.schedule_id,
                        principalTable: "action_schedules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_action_schedule_runs_ran_at",
                table: "action_schedule_runs",
                column: "ran_at");

            migrationBuilder.CreateIndex(
                name: "ix_action_schedule_runs_schedule_id_due_at",
                table: "action_schedule_runs",
                columns: new[] { "schedule_id", "due_at" });

            migrationBuilder.CreateIndex(
                name: "ix_action_schedules_active_next_run_at",
                table: "action_schedules",
                columns: new[] { "active", "next_run_at" });

            migrationBuilder.CreateIndex(
                name: "ix_action_schedules_datacenter_id",
                table: "action_schedules",
                column: "datacenter_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_revocation_links_request_id",
                table: "admin_revocation_links",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_revocation_links_token_hash",
                table: "admin_revocation_links",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_admin_revocations_assignment_id",
                table: "admin_revocations",
                column: "assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_admin_revocations_status_expires_at",
                table: "admin_revocations",
                columns: new[] { "status", "expires_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_conversations_owner_id_created_at",
                table: "ai_conversations",
                columns: new[] { "owner_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_conversations_updated_at",
                table: "ai_conversations",
                column: "updated_at");

            migrationBuilder.CreateIndex(
                name: "ix_api_token_mandates_token_id",
                table: "api_token_mandates",
                column: "token_id");

            migrationBuilder.CreateIndex(
                name: "ix_api_tokens_hash",
                table: "api_tokens",
                column: "hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_api_tokens_owner_id",
                table: "api_tokens",
                column: "owner_id");

            migrationBuilder.CreateIndex(
                name: "ix_app_packages_url",
                table: "app_packages",
                column: "url",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_archived_tasks_endpoint_id_started_at",
                table: "archived_tasks",
                columns: new[] { "endpoint_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_archived_tasks_endpoint_id_upid",
                table: "archived_tasks",
                columns: new[] { "endpoint_id", "upid" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_archived_tasks_endpoint_id_vm_id_started_at",
                table: "archived_tasks",
                columns: new[] { "endpoint_id", "vm_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_archived_tasks_started_at",
                table: "archived_tasks",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_audit_issues_taches_upid",
                table: "audit_issues_taches",
                column: "upid");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_correlation_id",
                table: "audit_log",
                column: "correlation_id",
                filter: "correlation_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_datacenter_id_entity_id",
                table: "audit_log",
                columns: new[] { "datacenter_id", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_datacenter_id_timestamp",
                table: "audit_log",
                columns: new[] { "datacenter_id", "timestamp" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_operation_number",
                table: "audit_log",
                column: "operation_number",
                filter: "operation_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_operation_short",
                table: "audit_log",
                column: "operation_short",
                filter: "operation_short IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_timestamp",
                table: "audit_log",
                column: "timestamp");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_upid",
                table: "audit_log",
                column: "upid",
                filter: "upid IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_availability_spans_end",
                table: "availability_spans",
                column: "end");

            migrationBuilder.CreateIndex(
                name: "ix_availability_spans_owner_id_kind_subject_end",
                table: "availability_spans",
                columns: new[] { "owner_id", "kind", "subject", "end" });

            migrationBuilder.CreateIndex(
                name: "ix_backup_mails_datacenter_id_job_id_scheduled_at",
                table: "backup_mails",
                columns: new[] { "datacenter_id", "job_id", "scheduled_at" });

            migrationBuilder.CreateIndex(
                name: "ix_backup_mails_run_key",
                table: "backup_mails",
                column: "run_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_backup_pauses_datacenter_id_node_resumed_at",
                table: "backup_pauses",
                columns: new[] { "datacenter_id", "node", "resumed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_bell_posts_at",
                table: "bell_posts",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_bell_posts_key",
                table: "bell_posts",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_client_app_installs_client_code",
                table: "client_app_installs",
                column: "client_code");

            migrationBuilder.CreateIndex(
                name: "ix_client_directory_accounts_group_id",
                table: "client_directory_accounts",
                column: "group_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_client_operations_project_id_template_id",
                table: "client_operations",
                columns: new[] { "project_id", "template_id" });

            migrationBuilder.CreateIndex(
                name: "ix_client_partners_partner_code",
                table: "client_partners",
                column: "partner_code");

            migrationBuilder.CreateIndex(
                name: "ix_client_runs_client_code_started_at",
                table: "client_runs",
                columns: new[] { "client_code", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_client_runs_ended_at",
                table: "client_runs",
                column: "ended_at");

            migrationBuilder.CreateIndex(
                name: "ix_client_runs_project_id_task_id",
                table: "client_runs",
                columns: new[] { "project_id", "task_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_client_service_days_day",
                table: "client_service_days",
                column: "day");

            migrationBuilder.CreateIndex(
                name: "ix_client_service_months_month",
                table: "client_service_months",
                column: "month");

            migrationBuilder.CreateIndex(
                name: "ix_clients_cc",
                table: "clients",
                column: "cc",
                unique: true,
                filter: "cc IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_clients_datacenter_id_pool",
                table: "clients",
                columns: new[] { "datacenter_id", "pool" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cloud_init_keys_fingerprint",
                table: "cloud_init_keys",
                column: "fingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_endpoints_kind_name",
                table: "endpoints",
                columns: new[] { "kind", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_endpoints_kind_number",
                table: "endpoints",
                columns: new[] { "kind", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_evacuation_disks_evacuation_id",
                table: "evacuation_disks",
                column: "evacuation_id");

            migrationBuilder.CreateIndex(
                name: "ix_evacuations_datacenter_id_source_node",
                table: "evacuations",
                columns: new[] { "datacenter_id", "source_node" },
                filter: "returned_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_external_people_source",
                table: "external_people",
                column: "source");

            migrationBuilder.CreateIndex(
                name: "ix_firewall_profile_applications_profile_key",
                table: "firewall_profile_applications",
                column: "profile_key");

            migrationBuilder.CreateIndex(
                name: "ix_group_members_user_id",
                table: "group_members",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_entra_group_id",
                table: "groups",
                column: "entra_group_id",
                unique: true,
                filter: "entra_group_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_groups_name",
                table: "groups",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_guest_links_from_address_from_container_to_address_to_conta",
                table: "guest_links",
                columns: new[] { "from_address", "from_container", "to_address", "to_container", "port", "source", "source_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_guest_links_last_seen",
                table: "guest_links",
                column: "last_seen");

            migrationBuilder.CreateIndex(
                name: "ix_ha_put_backs_datacenter_id_vm_id",
                table: "ha_put_backs",
                columns: new[] { "datacenter_id", "vm_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_health_decisions_ended_at",
                table: "health_decisions",
                column: "ended_at");

            migrationBuilder.CreateIndex(
                name: "ix_health_runs_started_at",
                table: "health_runs",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_job_step_events_job_id_index_at",
                table: "job_step_events",
                columns: new[] { "job_id", "index", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_job_steps_upid",
                table: "job_steps",
                column: "upid");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_operation_number",
                table: "jobs",
                column: "operation_number",
                filter: "operation_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_operation_short",
                table: "jobs",
                column: "operation_short",
                filter: "operation_short IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_started_at",
                table: "jobs",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_labo_environments_owner_id_name",
                table: "labo_environments",
                columns: new[] { "owner_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labo_environments_vlan_tag",
                table: "labo_environments",
                column: "vlan_tag",
                unique: true,
                filter: "vlan_tag IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_labo_extension_requests_environment_id",
                table: "labo_extension_requests",
                column: "environment_id",
                unique: true,
                filter: "state = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_labo_extension_requests_state_created_at",
                table: "labo_extension_requests",
                columns: new[] { "state", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_labo_models_name",
                table: "labo_models",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labo_ssh_keys_owner_id_fingerprint",
                table: "labo_ssh_keys",
                columns: new[] { "owner_id", "fingerprint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labo_template_access_template_vm_id_principal_type_principa",
                table: "labo_template_access",
                columns: new[] { "template_vm_id", "principal_type", "principal_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labo_templates_vm_id",
                table: "labo_templates",
                column: "vm_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_load_references_datacenter_id_saved_at",
                table: "load_references",
                columns: new[] { "datacenter_id", "saved_at" });

            migrationBuilder.CreateIndex(
                name: "ix_log_alert_firings_alert_id_at",
                table: "log_alert_firings",
                columns: new[] { "alert_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_shutdowns_datacenter_id_node_restarted_at",
                table: "maintenance_shutdowns",
                columns: new[] { "datacenter_id", "node", "restarted_at" });

            migrationBuilder.CreateIndex(
                name: "ix_network_devices_ip",
                table: "network_devices",
                column: "ip",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_network_firewalls_gateway_ip",
                table: "network_firewalls",
                column: "gateway_ip",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_destinations_owner_id_route",
                table: "notification_destinations",
                columns: new[] { "owner_id", "route" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notifications_created_at",
                table: "notifications",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_notifications_entity_type_entity_id",
                table: "notifications",
                columns: new[] { "entity_type", "entity_id" },
                filter: "entity_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_object_group_members_type_member_id",
                table: "object_group_members",
                columns: new[] { "type", "member_id" });

            migrationBuilder.CreateIndex(
                name: "ix_object_groups_name",
                table: "object_groups",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_passkey_job_scopes_reference",
                table: "passkey_job_scopes",
                column: "reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_passkey_remote_revocations_connector_id_scope_id",
                table: "passkey_remote_revocations",
                columns: new[] { "connector_id", "scope_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pbs_restore_tests_datacenter_id_cleaned",
                table: "pbs_restore_tests",
                columns: new[] { "datacenter_id", "cleaned" });

            migrationBuilder.CreateIndex(
                name: "ix_pbs_restore_tests_server_id_store_namespace_backup_type_bac",
                table: "pbs_restore_tests",
                columns: new[] { "server_id", "store", "namespace", "backup_type", "backup_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_probes_client_code_name",
                table: "probes",
                columns: new[] { "client_code", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_qemu_disks_away_datacenter_id_vm_id_disk",
                table: "qemu_disks_away",
                columns: new[] { "datacenter_id", "vm_id", "disk" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ram_reclaim_inflations_datacenter_id_vm_id",
                table: "ram_reclaim_inflations",
                columns: new[] { "datacenter_id", "vm_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_relocations_job_id",
                table: "relocations",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "ix_relocations_state_reminder_at",
                table: "relocations",
                columns: new[] { "state", "reminder_at" });

            migrationBuilder.CreateIndex(
                name: "ix_report_mail_sends_slot",
                table: "report_mail_sends",
                column: "slot",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_report_run_items_run_id_key",
                table: "report_run_items",
                columns: new[] { "run_id", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_report_runs_confirmed_at",
                table: "report_runs",
                column: "confirmed_at");

            migrationBuilder.CreateIndex(
                name: "ix_report_runs_kind_datacenter_id_id",
                table: "report_runs",
                columns: new[] { "kind", "datacenter_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_role_assignments_principal_type_principal_id",
                table: "role_assignments",
                columns: new[] { "principal_type", "principal_id" });

            migrationBuilder.CreateIndex(
                name: "ix_role_assignments_principal_type_principal_id_profile_scope_",
                table: "role_assignments",
                columns: new[] { "principal_type", "principal_id", "profile", "scope_type", "scope_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_roles_name",
                table: "roles",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_maintenances_datacenter_id",
                table: "scheduled_maintenances",
                column: "datacenter_id");

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_maintenances_state_run_at",
                table: "scheduled_maintenances",
                columns: new[] { "state", "run_at" });

            migrationBuilder.CreateIndex(
                name: "ix_snapshot_expiries_datacenter_id",
                table: "snapshot_expiries",
                column: "datacenter_id");

            migrationBuilder.CreateIndex(
                name: "ix_snapshot_expiries_job_id",
                table: "snapshot_expiries",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "ix_snapshot_expiries_state_due_at",
                table: "snapshot_expiries",
                columns: new[] { "state", "due_at" });

            migrationBuilder.CreateIndex(
                name: "ix_token_arming_requests_state_expires_at",
                table: "token_arming_requests",
                columns: new[] { "state", "expires_at" });

            migrationBuilder.CreateIndex(
                name: "ix_token_arming_requests_token_id_datacenter_id_state",
                table: "token_arming_requests",
                columns: new[] { "token_id", "datacenter_id", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_trash_items_deleted_at",
                table: "trash_items",
                column: "deleted_at");

            migrationBuilder.CreateIndex(
                name: "ix_user_languages_email",
                table: "user_languages",
                column: "email");

            migrationBuilder.CreateIndex(
                name: "ix_user_themes_theme_id",
                table: "user_themes",
                column: "theme_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_login",
                table: "users",
                column: "login",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vulnerability_findings_datacenter_id_vm_id_fixed_at",
                table: "vulnerability_findings",
                columns: new[] { "datacenter_id", "vm_id", "fixed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_vulnerability_findings_fixed_at",
                table: "vulnerability_findings",
                column: "fixed_at");

            migrationBuilder.CreateIndex(
                name: "ix_vulnerability_findings_last_seen",
                table: "vulnerability_findings",
                column: "last_seen");

            migrationBuilder.CreateIndex(
                name: "ix_vulnerability_mutes_kind_value",
                table: "vulnerability_mutes",
                columns: new[] { "kind", "value" });

            migrationBuilder.CreateIndex(
                name: "ix_wall_links_hash",
                table: "wall_links",
                column: "hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_wall_links_wall_id",
                table: "wall_links",
                column: "wall_id");

            migrationBuilder.CreateIndex(
                name: "ix_walls_name",
                table: "walls",
                column: "name",
                unique: true);

            // What follows does not come from the model: audit read view, separate accounts, append-only audit, shipped data.

            // Reading the log: each entry with the outcome of its task (success if all outcomes are, state and duration of the most
            // recent one). The audit context reads this view (WilcoDbContext.AuditLogView) and writes to the table.
            migrationBuilder.Sql("""
                CREATE VIEW audit_log_lu AS
                SELECT a.id, a.timestamp, a.user_id, a.user_email, a.action, a.entity_type, a.entity_id, a.entity_name, a.datacenter_id,
                       a.datacenter_name, a.details, a.detail_parts,
                       a.success AND COALESCE(o.success, TRUE) AS success,
                       COALESCE(o.duration_ms, a.duration_ms) AS duration_ms,
                       a.ip_address, a.correlation_id, a.upid,
                       COALESCE(o.task_status, a.task_status) AS task_status,
                       a.operation_number, a.operation_short, a.origin, a.previous_hash, a.hash
                FROM audit_log a
                LEFT JOIN LATERAL (
                    SELECT bool_and(i.success) AS success,
                           (array_agg(i.task_status ORDER BY i.id DESC))[1] AS task_status,
                           (array_agg(i.duration_ms ORDER BY i.id DESC) FILTER (WHERE i.duration_ms IS NOT NULL))[1] AS duration_ms
                    FROM audit_issues_taches i
                    WHERE a.upid IS NOT NULL AND i.upid = a.upid) o ON TRUE;
                """);

            // Separate accounts (DatabaseAccounts). Idempotent function, replayed at each start and after a database restore: roles created
            // if missing (shared by the server), rights set again on all tables.
            // wilco_app: everything except the audit; wilco_audit: adding to and reading the audit, number counter; wilco_portail: portail_vue_* views.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION wilco_comptes_appliquer() RETURNS void LANGUAGE plpgsql AS $fn$
                DECLARE
                    r text;
                    s text;
                BEGIN
                    FOREACH r IN ARRAY ARRAY['wilco_app', 'wilco_audit', 'wilco_portail'] LOOP
                        IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
                            BEGIN
                                EXECUTE format('CREATE ROLE %I NOLOGIN', r);
                            EXCEPTION
                                WHEN duplicate_object OR unique_violation THEN NULL; -- créé au même moment pour une autre base du serveur
                                WHEN insufficient_privilege THEN
                                    RAISE EXCEPTION 'Comptes séparés : le compte % doit pouvoir créer le rôle % (CREATEROLE)', current_user, r;
                            END;
                        END IF;
                    END LOOP;

                    GRANT USAGE ON SCHEMA public TO wilco_app, wilco_audit, wilco_portail;
                    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO wilco_app;
                    GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO wilco_app;
                    REVOKE ALL ON audit_log, audit_issues_taches, audit_log_lu, __ef_migrations FROM wilco_app;
                    REVOKE ALL ON ALL TABLES IN SCHEMA public FROM wilco_audit, wilco_portail;
                    REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM wilco_audit, wilco_portail;
                    GRANT SELECT, INSERT ON audit_log, audit_issues_taches TO wilco_audit;
                    GRANT SELECT ON audit_log_lu TO wilco_audit;
                    GRANT SELECT, INSERT, UPDATE ON operation_counters TO wilco_audit;
                    FOR s IN SELECT pg_get_serial_sequence(t, 'id') FROM unnest(ARRAY['audit_log', 'audit_issues_taches']) t LOOP
                        EXECUTE format('REVOKE ALL ON SEQUENCE %s FROM wilco_app', s);
                        EXECUTE format('GRANT USAGE ON SEQUENCE %s TO wilco_audit', s);
                    END LOOP;
                    FOR s IN SELECT quote_ident(viewname) FROM pg_views WHERE schemaname = 'public' AND viewname LIKE 'portail\_vue\_%' LOOP
                        EXECUTE format('GRANT SELECT ON %s TO wilco_portail', s);
                    END LOOP;
                END;
                $fn$;
                REVOKE ALL ON FUNCTION wilco_comptes_appliquer() FROM PUBLIC;
                """);

            // Append-only audit, even for the owner: no change, no deletion, no truncation.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION audit_ajout_seul() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    RAISE EXCEPTION 'Audit en ajout seul : % refusé sur %', TG_OP, TG_TABLE_NAME;
                END;
                $fn$;
                CREATE OR REPLACE TRIGGER audit_log_ajout_seul BEFORE UPDATE OR DELETE ON audit_log
                    FOR EACH ROW EXECUTE FUNCTION audit_ajout_seul();
                CREATE OR REPLACE TRIGGER audit_log_sans_vidage BEFORE TRUNCATE ON audit_log
                    FOR EACH STATEMENT EXECUTE FUNCTION audit_ajout_seul();
                CREATE OR REPLACE TRIGGER audit_issues_taches_ajout_seul BEFORE UPDATE OR DELETE ON audit_issues_taches
                    FOR EACH ROW EXECUTE FUNCTION audit_ajout_seul();
                CREATE OR REPLACE TRIGGER audit_issues_taches_sans_vidage BEFORE TRUNCATE ON audit_issues_taches
                    FOR EACH STATEMENT EXECUTE FUNCTION audit_ajout_seul();
                """);
            migrationBuilder.Sql("SELECT wilco_comptes_appliquer();");

            // Main wall (address /wall): its default blocks, in their order (12-column grid).
            migrationBuilder.Sql("""
                INSERT INTO walls (name, title, is_main, refresh_seconds, force_dark, blocks_json, updated_at, updated_by)
                VALUES ('principal', 'Principal', TRUE, NULL, FALSE, '[
                  {"kind":"Datacenters","x":0,"y":0,"w":12,"h":4,"datacenterIds":null,"warningPercent":null,"criticalPercent":null,"maxRows":null},
                  {"kind":"HealthAlerts","x":0,"y":4,"w":4,"h":4,"datacenterIds":null,"warningPercent":null,"criticalPercent":null,"maxRows":null},
                  {"kind":"RunningVms","x":4,"y":4,"w":2,"h":2,"datacenterIds":null,"warningPercent":null,"criticalPercent":null,"maxRows":null},
                  {"kind":"ClientIncidents","x":4,"y":6,"w":2,"h":2,"datacenterIds":null,"warningPercent":null,"criticalPercent":null,"maxRows":null},
                  {"kind":"Ongoing","x":6,"y":4,"w":6,"h":4,"datacenterIds":null,"warningPercent":null,"criticalPercent":null,"maxRows":null}
                ]'::jsonb, now(), '')
                ON CONFLICT (name) DO NOTHING;
                """);

            // Shipped firewall profiles, seeded once: once deleted, they only come back through "Restore the templates".
            var now = DateTimeOffset.UtcNow;
            foreach (var row in Entities.Services.FirewallProfileRules.Builtins().Select(b => FirewallProfileStore.ToRow(b, Entities.Constants.Product.Id, now)))
            {
                migrationBuilder.InsertData("firewall_profiles",
                    ["key", "name", "description", "builtin_key", "version", "policy_in", "policy_out", "enable_firewall", "rules_json", "variables_json", "updated_at", "updated_by"],
                    [row.Key, row.Name, row.Description, row.BuiltinKey, row.Version, row.PolicyIn, row.PolicyOut, row.EnableFirewall, row.RulesJson, row.VariablesJson, row.UpdatedAt, row.UpdatedBy]);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP VIEW IF EXISTS audit_log_lu;
                DROP FUNCTION IF EXISTS wilco_comptes_appliquer();
                """);

            migrationBuilder.DropTable(
                name: "action_schedule_runs");

            migrationBuilder.DropTable(
                name: "admin_revocation_links");

            migrationBuilder.DropTable(
                name: "admin_revocations");

            migrationBuilder.DropTable(
                name: "ai_conversations");

            migrationBuilder.DropTable(
                name: "api_token_mandates");

            migrationBuilder.DropTable(
                name: "api_tokens");

            migrationBuilder.DropTable(
                name: "app_packages");

            migrationBuilder.DropTable(
                name: "app_settings");

            migrationBuilder.DropTable(
                name: "archived_tasks");

            migrationBuilder.DropTable(
                name: "audit_issues_taches");

            migrationBuilder.DropTable(
                name: "audit_log");

            migrationBuilder.DropTable(
                name: "availability_spans");

            migrationBuilder.DropTable(
                name: "backup_coverage_days");

            migrationBuilder.DropTable(
                name: "backup_mails");

            migrationBuilder.DropTable(
                name: "backup_pauses");

            migrationBuilder.DropTable(
                name: "bell_posts");

            migrationBuilder.DropTable(
                name: "bell_preferences");

            migrationBuilder.DropTable(
                name: "bell_reads");

            migrationBuilder.DropTable(
                name: "brand_assets");

            migrationBuilder.DropTable(
                name: "client_app_installs");

            migrationBuilder.DropTable(
                name: "client_directory_accounts");

            migrationBuilder.DropTable(
                name: "client_directory_groups");

            migrationBuilder.DropTable(
                name: "client_operations");

            migrationBuilder.DropTable(
                name: "client_partners");

            migrationBuilder.DropTable(
                name: "client_runs");

            migrationBuilder.DropTable(
                name: "client_service_days");

            migrationBuilder.DropTable(
                name: "client_service_months");

            migrationBuilder.DropTable(
                name: "clients");

            migrationBuilder.DropTable(
                name: "cloud_init_keys");

            migrationBuilder.DropTable(
                name: "cluster_power_offs");

            migrationBuilder.DropTable(
                name: "dashboard_layouts");

            migrationBuilder.DropTable(
                name: "debian_tracker");

            migrationBuilder.DropTable(
                name: "docker_composes");

            migrationBuilder.DropTable(
                name: "docker_hosts");

            migrationBuilder.DropTable(
                name: "docker_key");

            migrationBuilder.DropTable(
                name: "docker_previous_images");

            migrationBuilder.DropTable(
                name: "email_verifications");

            migrationBuilder.DropTable(
                name: "endoflife_products");

            migrationBuilder.DropTable(
                name: "evacuation_disks");

            migrationBuilder.DropTable(
                name: "exploit_feeds");

            migrationBuilder.DropTable(
                name: "external_people");

            migrationBuilder.DropTable(
                name: "firewall_profile_applications");

            migrationBuilder.DropTable(
                name: "firewall_profiles");

            migrationBuilder.DropTable(
                name: "group_members");

            migrationBuilder.DropTable(
                name: "guest_links");

            migrationBuilder.DropTable(
                name: "guest_os");

            migrationBuilder.DropTable(
                name: "guest_service_ports");

            migrationBuilder.DropTable(
                name: "ha_put_backs");

            migrationBuilder.DropTable(
                name: "health_decisions");

            migrationBuilder.DropTable(
                name: "health_runs");

            migrationBuilder.DropTable(
                name: "helper_script_catalog");

            migrationBuilder.DropTable(
                name: "integrations");

            migrationBuilder.DropTable(
                name: "iso_sources");

            migrationBuilder.DropTable(
                name: "job_phases");

            migrationBuilder.DropTable(
                name: "job_step_events");

            migrationBuilder.DropTable(
                name: "job_step_outputs");

            migrationBuilder.DropTable(
                name: "job_steps");

            migrationBuilder.DropTable(
                name: "labo_extension_requests");

            migrationBuilder.DropTable(
                name: "labo_models");

            migrationBuilder.DropTable(
                name: "labo_quotas");

            migrationBuilder.DropTable(
                name: "labo_settings");

            migrationBuilder.DropTable(
                name: "labo_ssh_keys");

            migrationBuilder.DropTable(
                name: "labo_template_access");

            migrationBuilder.DropTable(
                name: "labo_templates");

            migrationBuilder.DropTable(
                name: "labo_vms");

            migrationBuilder.DropTable(
                name: "load_cpu_targets");

            migrationBuilder.DropTable(
                name: "load_references");

            migrationBuilder.DropTable(
                name: "log_alert_firings");

            migrationBuilder.DropTable(
                name: "log_alerts");

            migrationBuilder.DropTable(
                name: "maintenance_shutdowns");

            migrationBuilder.DropTable(
                name: "msrc_documents");

            migrationBuilder.DropTable(
                name: "network_devices");

            migrationBuilder.DropTable(
                name: "network_firewalls");

            migrationBuilder.DropTable(
                name: "network_tunnels");

            migrationBuilder.DropTable(
                name: "network_unifi_controllers");

            migrationBuilder.DropTable(
                name: "network_vlans");

            migrationBuilder.DropTable(
                name: "node_consoles");

            migrationBuilder.DropTable(
                name: "node_management_cards");

            migrationBuilder.DropTable(
                name: "node_preferences");

            migrationBuilder.DropTable(
                name: "node_ssh_hosts");

            migrationBuilder.DropTable(
                name: "node_ssh_key");

            migrationBuilder.DropTable(
                name: "notification_choices");

            migrationBuilder.DropTable(
                name: "notification_destinations");

            migrationBuilder.DropTable(
                name: "notification_rules");

            migrationBuilder.DropTable(
                name: "notification_silences");

            migrationBuilder.DropTable(
                name: "notification_states");

            migrationBuilder.DropTable(
                name: "notifications");

            migrationBuilder.DropTable(
                name: "object_group_members");

            migrationBuilder.DropTable(
                name: "operation_counters");

            migrationBuilder.DropTable(
                name: "osv_queries");

            migrationBuilder.DropTable(
                name: "osv_vulnerabilities");

            migrationBuilder.DropTable(
                name: "passkey_job_scopes");

            migrationBuilder.DropTable(
                name: "passkey_remote_revocations");

            migrationBuilder.DropTable(
                name: "pbs_restore_tests");

            migrationBuilder.DropTable(
                name: "probe_client_alerts");

            migrationBuilder.DropTable(
                name: "probes");

            migrationBuilder.DropTable(
                name: "qemu_disks_away");

            migrationBuilder.DropTable(
                name: "ram_reclaim_inflations");

            migrationBuilder.DropTable(
                name: "relocations");

            migrationBuilder.DropTable(
                name: "report_layouts");

            migrationBuilder.DropTable(
                name: "report_mail_sends");

            migrationBuilder.DropTable(
                name: "report_run_items");

            migrationBuilder.DropTable(
                name: "reverse_proxies");

            migrationBuilder.DropTable(
                name: "role_assignments");

            migrationBuilder.DropTable(
                name: "roles");

            migrationBuilder.DropTable(
                name: "scheduled_maintenances");

            migrationBuilder.DropTable(
                name: "server_classes");

            migrationBuilder.DropTable(
                name: "signin_directory");

            migrationBuilder.DropTable(
                name: "signin_providers");

            migrationBuilder.DropTable(
                name: "snapshot_expiries");

            migrationBuilder.DropTable(
                name: "task_archive_cursors");

            migrationBuilder.DropTable(
                name: "themes");

            migrationBuilder.DropTable(
                name: "token_arming_requests");

            migrationBuilder.DropTable(
                name: "trash_items");

            migrationBuilder.DropTable(
                name: "usage_snapshots");

            migrationBuilder.DropTable(
                name: "user_bulk_bars");

            migrationBuilder.DropTable(
                name: "user_display_scales");

            migrationBuilder.DropTable(
                name: "user_languages");

            migrationBuilder.DropTable(
                name: "user_live_windows");

            migrationBuilder.DropTable(
                name: "user_snapshot_before_updates");

            migrationBuilder.DropTable(
                name: "user_themes");

            migrationBuilder.DropTable(
                name: "user_tile_styles");

            migrationBuilder.DropTable(
                name: "vulnerability_findings");

            migrationBuilder.DropTable(
                name: "vulnerability_mutes");

            migrationBuilder.DropTable(
                name: "vulnerability_sources");

            migrationBuilder.DropTable(
                name: "vulnerability_waits");

            migrationBuilder.DropTable(
                name: "wall_links");

            migrationBuilder.DropTable(
                name: "web_certificate");

            migrationBuilder.DropTable(
                name: "web_links");

            migrationBuilder.DropTable(
                name: "webhooks");

            migrationBuilder.DropTable(
                name: "action_schedules");

            migrationBuilder.DropTable(
                name: "partners");

            migrationBuilder.DropTable(
                name: "evacuations");

            migrationBuilder.DropTable(
                name: "groups");

            migrationBuilder.DropTable(
                name: "users");

            migrationBuilder.DropTable(
                name: "jobs");

            migrationBuilder.DropTable(
                name: "labo_environments");

            migrationBuilder.DropTable(
                name: "object_groups");

            migrationBuilder.DropTable(
                name: "report_runs");

            migrationBuilder.DropTable(
                name: "walls");

            migrationBuilder.DropTable(
                name: "endpoints");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS audit_ajout_seul();");
        }
    }
}
