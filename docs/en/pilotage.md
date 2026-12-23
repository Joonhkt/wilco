# Management {#pilotage-direction}

This page helps management follow the lab without going into the technical details. It answers three questions: who uses the lab and what it costs, when to buy hardware and how much, and what the lab brings in. The figures are aggregated and read-only, on the [Dashboard](dashboard.md) of the **Management** profile.

## At a glance {#en-resume}

- **[Use of the lab](#que-lire)**: see which teams use it and whether there is room left.
- **[Costs](#comment-les-chiffres-sont-calcules)**: understand what the lab and each datacenter cost.
- **[Purchase decision](#etapes)**: know when the ceiling will be reached and what to buy.
- **[Assumptions](#hypotheses-a-regler)**: set the prices and durations used in the calculations.

## Read the figures {#etapes}

Follow these steps to read the three answers in order, then prepare a version for a committee.

1. Open **Dashboard**, then the **Management** reading.

   ![The Management reading](../images/pilotage-1-en.png)

2. **Monthly cost**: the lab, and the infrastructure datacenter by datacenter.

   ![Monthly cost](../images/pilotage-2-en.png)

3. **Purchase decision**: how long until the ceiling is reached, and what to buy.

   ![Purchase decision](../images/pilotage-3-en.png)

4. **Return on investment**: the time the lab saved, its value, and how many times it covers its cost.

   ![Return on investment](../images/pilotage-4-en.png)

5. For a committee, open the **⋯** menu › **Print**, then choose “Save as PDF”. The printed version is laid out for this.

6. If the figures look wrong, set the assumptions in **Administration › Settings › Management**.

   ![Settings, Management](../images/pilotage-5-en.png)

## Good to know {#bon-a-savoir}

- An Infra admin can add these widgets to their own dashboard.
- No purchase date is shown before two days of measurements.

## What to read {#que-lire}

Each widget answers one question. This table helps you find the right one.

| Widget | The question | What it shows |
|---|---|---|
| **Lab RAM** | Is there room left? | Reserved, ceiling, remaining (orange at 70%, red at 90%). |
| **Lab by team** | Who uses it? | Per team: people, environments, RAM, cost. |
| **Lab trend** | Is usage growing? | 30 or 90 days: RAM, environments, people, creations. |
| **Top lab users** | Who reserves the most? | The top 10, with team and cost. |
| **Monthly cost** | How much? | Lab (and the most expensive teams), infrastructure per datacenter. |
| **Purchase decision** | When to buy? | “Ceiling reached in ~N weeks”; “for 5 more people: Y node(s) of 512 GB”. |
| **Return on investment** | What does the lab bring in? | Time saved over 30 days, its value, how many times it covers the cost. |

## How the figures are computed {#comment-les-chiffres-sont-calcules}

You may have to explain an amount. Here is what goes into each calculation.

- **Team**: it is the person's first **group** ([Permissions](droits.md)), otherwise their profile, otherwise “No team”.
- **Reserved RAM**: it is that of each environment, running or not.
- **Ceiling**: it comes from the [lab settings](labo-admin.md), otherwise from the setting. Without either, it is the RAM of the lab cluster minus its other VMs.
- **Cost of the lab**: reserved RAM × cost of a GB.
- **Cost of the infrastructure**: RAM × cost of a GB + storage × cost of a TB, to the euro. All the nodes count, even offline. The total adds up the datacenters shown.
- **Purchase decision**: the pace is that of the reserved RAM over 30 days. The remaining RAM divided by this pace gives the date. The need is expressed in **standard nodes**, rounded up.
- **Return on investment**: environments created × minutes saved ÷ 60 × hourly cost.

## History {#historique}

Trends rely on a **snapshot** taken every night at 1 am and kept for 2 years. History starts when the service goes live: what came before is not rebuilt.

## Assumptions to set {#hypotheses-a-regler}

The amounts are only as good as these assumptions: replace the default values with your own. They are in the **Management** group of the [Settings](parametres.md), open to Infra admins and to the **Set the costs** function. Every change is logged.

| Setting | Default |
|---|---|
| Monthly cost of a GB of RAM / a TB of storage | €2 / €15 |
| RAM of a standard node | 512 GB |
| Minutes saved per environment / hourly cost | 90 min / €50 |
| More people (purchase decision) | 5 |
| Growth pace period | 30 days |
| Lab RAM ceiling | 0 (RAM of the lab cluster) |
| Top users | 10 |
| Snapshot: time, retention | 1 am, 730 days |

## Limits {#limites}

These figures are **estimates**, as accurate as the assumptions. Keep two things in mind:

- The RAM is the RAM that is **reserved**, not the RAM that is consumed.
- The cost of the infrastructure is based on its capacity, not its usage.

## Rights {#droits}

To open these figures to someone, give them the **Management** profile: it gives access to this dashboard, the help and their account, nothing else.
