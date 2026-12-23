namespace Entities.Services;

/// <summary>Stack template offered at creation ("Template"): name, starting compose.yaml and .env, to adapt before creating.</summary>
public sealed record DockerStackTemplate(string Id, string Name, string Compose, string Env);

/// <summary>Starting stacks of the creation dialog: a few common services, files to review before creating.</summary>
public static class DockerStackTemplates
{
    public static readonly IReadOnlyList<DockerStackTemplate> All =
    [
        new("uptime-kuma", "Uptime Kuma (sondes)", """
            services:
              uptime-kuma:
                image: louislam/uptime-kuma:1
                ports:
                  - "3001:3001"
                volumes:
                  - uptime-kuma:/app/data
                restart: unless-stopped

            volumes:
              uptime-kuma:
            """, ""),
        new("grafana", "Grafana", """
            services:
              grafana:
                image: grafana/grafana:11.2.0
                ports:
                  - "3000:3000"
                env_file: .env
                volumes:
                  - grafana-data:/var/lib/grafana
                restart: unless-stopped

            volumes:
              grafana-data:
            """, "GF_SECURITY_ADMIN_USER=admin\nGF_SECURITY_ADMIN_PASSWORD=change-me\n"),
        new("nginx", "Nginx (site statique)", """
            services:
              web:
                image: nginx:1.27-alpine
                ports:
                  - "8080:80"
                volumes:
                  - ./html:/usr/share/nginx/html:ro
                restart: unless-stopped
            """, ""),
        new("postgres", "PostgreSQL", """
            services:
              db:
                image: postgres:16
                env_file: .env
                volumes:
                  - db-data:/var/lib/postgresql/data
                restart: unless-stopped

            volumes:
              db-data:
            """, "POSTGRES_USER=app\nPOSTGRES_PASSWORD=change-me\nPOSTGRES_DB=app\n")
    ];

    public static DockerStackTemplate? Find(string? id) => All.FirstOrDefault(t => t.Id == id);
}
