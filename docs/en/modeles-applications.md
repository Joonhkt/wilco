# App templates {#modeles-applications}

A template lets someone install an app in a Linux VM without being given any command. You write it once: where the app comes from, how it installs, and what the person who runs it may choose (version, port…). {app} then installs it through the QEMU agent, always in the VM and never on the node.

## At a glance {#en-resume}

- **[Write a template](#ecrire)**: prepare an installation, and choose who can run it and where.
- **[Protect the install line](#regles-de-l-auteur)**: write a template whose parameters nobody can misuse.
- **[Install an app](#installer)**: choose a template, give its values and follow the job.
- **[Go through Claude](#mcp)**: start an installation through MCP, with arming.
- **[Set the limits](#reglages)**: set the size of the files, the lifetime of the link and the use of http.

## Writing a template {#ecrire}

This part is for the person who prepares the installations. You need the **Manage app templates** function (Infra admin by default). An API or MCP key can never write a template.

1. Open **Tools › App templates**, then **New template**.
2. Give a name and a key (`web-app`: lowercase letters, digits, dashes).
3. Choose the **source**:
   - **Command line** runs in the work folder (`git clone …`, `curl … -o …`).
   - **File to download** asks for an `https` URL and, preferably, its SHA-256. Without it, the card says “not checked”. The URL holds no account and no password: use a secret parameter.
   - **File on the server** is uploaded once to {app} (1 GiB at most by default). The VM fetches it through a **one-time link**, then checks its SHA-256.
4. Write the **install** line. `{{fichier}}` is the downloaded file, and `{{version}}` or `{{port}}` a declared parameter.
5. Declare the parameters, 8 at most: version, port, domain, integer, choice, text (with its pattern) or secret.
6. Choose **Who** can run it (everyone, groups, people) and **Where**: the lab environments, these and the test datacenters, or all VMs.

- A `curl … | sh` source or a URL without SHA-256 hands control of the VM to the site that serves it: pin the version.
- A **secret** is typed in the editor. It is encrypted, never read back, and never shown to the person who runs the template. If you change the source or the install command, type it again: the old one is forgotten.
- The “lab environments” are the VMs created by the Lab space, whatever the datacenter name.
- Each save raises the revision of the template and is audited.

### Protecting the install line {#regles-de-l-auteur}

{app} passes each value through a read-only shell variable: `{{port}}` becomes `"${WILCO_P_PORT}"`. The value is therefore never read as a command. Saving refuses the forms that would break this protection:

| Refused when saving | Write this instead |
|---|---|
| A parameter inside quotes or after a backslash | `{{x}}` alone |
| `${{x}}` | `{{x}}` alone |
| A parameter in a calculation: `$(( ))`, `(( ))`, `[[ ]]`, `let`, `declare -i`, `${x:n}` or an index `a[ ]` | A command, for example `test {{n}} -gt 0` |

What saving cannot see remains your responsibility:

- **Never use a parameter in a shell calculation**, not even through an intermediate variable (`k={{x}}; echo $((k))`). Bash could read another variable there, for example a secret.
- Do not use a parameter as a variable name (`printf -v {{x}}`, `read {{x}}`): the person who runs the template would choose the variable written.
- `eval`, `trap`, `sh -c` and `${v@P}` read the value again as code. Avoid them with a parameter.
- A secret may contain `$`. Do not place it in a calculation or in a variable name.

## Installing an app {#installer}

Here you choose a template and its values, without seeing or writing any command. The VM must be running and its QEMU agent must answer.

1. Open the VM page, then **⋯** › **Install an app**. You can also go through **Tools › App templates › Install** and choose the VM.
2. Choose the template and its values.
3. Click **Install**. A job runs four steps: **Checks**, **Source**, **Install**, **Cleanup**.

- The first failed step stops the rest, but the work folder is always cleaned up.
- The VM must have `curl` or `wget`, and `sha256sum`.
- The output of each step can be read in the job. Secrets are masked there, as in the audit log. A piece of a secret of at least 4 characters is masked too, even inside an ordinary word.

### Accepted values {#valeurs}

- A value contains unaccented letters, digits, spaces and `. _ : / @ % + = , ~ - ? & # !`. Other characters are refused, and so are the name `_` alone and the text `WILCO_P_`. A choice that contains one is refused as soon as the template is saved.
- `[` and `]` are only accepted around an IPv6 address, as in `https://[2001:db8::1]:8443/app.tgz`.
- An integer contains only digits, with an optional minus sign.

### Who may run it {#qui-peut-lancer}

- **Who** holds the exact name of a group of the Permissions page, or the sign-in name of a person (often their email address with OpenID or a directory), separated by commas. An unknown name opens the template to nobody.
- On **their own lab environment**, a person runs any “Lab environments” template that is open to them, with no other right.
- Elsewhere, the template must be open to them and allowed in that place. They also need the **Install an app** function on the VM.
- In production, arming is asked for.

## By Claude (MCP) {#mcp}

An assistant can list the templates (`list_app_templates`) and install one (`install_app_template`). The key must have the **Apps (templates)** right, to be ticked on purpose, and each template asks for arming.

### With arming by passkey {#avec-passkey}

If the “Production arming by passkey” setting is on, the installation no longer goes through MCP. It is also refused on a test datacenter. In production, it is done in the interface:

1. Click **Prepare**: {app} shows each exact command, with the secrets and the link masked.
2. Sign these commands and the target VM with your passkey.
3. Click **Install**: the signed plan is run as is.

- The plan serves only once and lasts no longer than the download link. Prepare it again if the template, the VM or your rights changed.
- With a secret, the lines start with `: ••••;`. This is a random text, without effect in the VM, that keeps the secret from being guessed from the signature.

## Settings {#reglages}

Three [settings](parametres.md) set the limits of the templates. The duration and the output of each step follow the settings of the command in a VM.

| Setting | Default | Effect |
|---|---|---|
| `operations.applications.fichier-max` | 1024 MiB | Maximum size of a file uploaded to the server. |
| `operations.applications.http-permis` | No | Allows an http URL. The SHA-256 is then required. |
| `operations.applications.lien-duree` | 15 min | Lifetime of the one-time link. |

To start, you can write a template for nginx (`apt-get install -y nginx`), Docker Engine (official script, pinned) or Node exporter (GitHub archive with its SHA-256).
