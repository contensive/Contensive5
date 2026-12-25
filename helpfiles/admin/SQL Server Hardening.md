## What Is SQL Server Hardening?

SQL Server includes a feature called **xp_cmdshell** that allows SQL commands to execute operating system commands directly. If enabled, an attacker who gains access to the database can use it to run arbitrary commands on the server. Contensive automatically attempts to disable xp_cmdshell and install a trigger that prevents it from being re-enabled.

---

## What Happens During Upgrade

Each time the application upgrades, it checks the state of xp_cmdshell on the SQL Server instance:

1. **Detection** — Queries `sys.configurations` to determine whether xp_cmdshell is currently enabled.
2. **Disable** — If enabled, attempts to disable it using `sp_configure`.
3. **Revoke** — Removes the public execute permission on xp_cmdshell.
4. **Block trigger** — Creates a server-level DDL trigger (`trg_block_xp_cmdshell`) that automatically rolls back any attempt to re-enable xp_cmdshell.

If the application's database account does not have sufficient SQL Server permissions, the upgrade will log an error and save the SQL scripts to the **privateFiles/sqlServerHardening** folder so a database administrator can run them manually.

---

## When Manual Action Is Required

If you see a log error containing **"SQL Server hardening incomplete"**, the application was unable to apply one or more hardening steps because its database account lacks the required permissions. This is common and expected in environments where the application account is not a sysadmin.

A database administrator must run the scripts manually to complete the hardening.

---

## How to Apply Hardening Manually

**Step 1 — Locate the scripts**

The scripts are saved to the site's private files folder under `sqlServerHardening/`. There are three files:

- **disable-xp-cmdshell.sql** — Disables xp_cmdshell and revokes public execute permission.
- **create-block-trigger.sql** — Creates a server-level trigger that prevents re-enabling xp_cmdshell.
- **verify-hardening.sql** — Queries the current hardening state so you can confirm everything is in place.

**Step 2 — Run the disable script**

Connect to the SQL Server instance using SQL Server Management Studio (SSMS) or another query tool with a **sysadmin** login. Open `disable-xp-cmdshell.sql` and execute it.

**Step 3 — Run the block trigger script**

Using the same sysadmin connection, open `create-block-trigger.sql` and execute it. This creates a server-level trigger named `trg_block_xp_cmdshell` that fires on `ALTER_INSTANCE` events and rolls back any command that attempts to re-enable xp_cmdshell.

**Step 4 — Verify**

Open `verify-hardening.sql` and execute it. You should see:

- **xp_cmdshell**: enabled = 0
- **trg_block_xp_cmdshell**: one row with is_disabled = 0

---

## Required SQL Server Permissions

| Step | Required Permission |
|---|---|
| Detect xp_cmdshell status | VIEW SERVER STATE |
| Disable xp_cmdshell | sysadmin role |
| Revoke public execute | sysadmin role |
| Create block trigger | CONTROL SERVER or sysadmin role |

The application's database account typically has only `db_owner` on its own database, which is not sufficient for server-level configuration changes. This is why manual intervention by a database administrator is often required.

---

## Troubleshooting

**"SQL Server hardening incomplete"** — The application detected that xp_cmdshell is enabled or the block trigger is missing, but could not fix it automatically. Follow the manual steps above.

**"Could not query xp_cmdshell status"** — The application account lacks VIEW SERVER STATE permission and cannot even check the current configuration. A database administrator should run the scripts manually and optionally grant VIEW SERVER STATE to the application account so future upgrades can detect the state.

**The block trigger is not being created** — Creating server-level triggers requires CONTROL SERVER or sysadmin. This is a higher privilege than most application accounts have. A database administrator must create the trigger.

**xp_cmdshell keeps getting re-enabled** — If the block trigger is not installed, another process or administrator may be re-enabling xp_cmdshell. Install the block trigger using `create-block-trigger.sql` to prevent this.
