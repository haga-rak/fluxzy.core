# TEST

> **Warning**
>  - Most tests are run against custom web servers (IIS, nginx, kestrel, har) which is not currently available in this solution.

# Test environment requirements

- Test must run on an elevated privilege (see below to run without it)
- Install a pcap engine 
- Add `true` and `false` commands must be available (windows only),  `git-bash` can provide these commands. 

# Running without elevated privileges (Linux)

On a machine where you cannot (or do not want to) grant privileges, run the suite with the
provided settings file:

```bash
dotnet test test/Fluxzy.Tests --settings test/no-elevation.runsettings
```

It sets `FLUXZY_NO_ELEVATION=1`, which has two effects:

- fluxzy never asks for privileges: no `pkexec` dialog, no `sudo`, and the `.password` file is ignored.
- tests declared with `[RequiresElevationFact]` / `[RequiresElevationTheory]` (raw packet capture)
  are reported as skipped instead of failing.

Rider and Visual Studio can use the same file through their test runner settings. The variable
can also be exported in the shell. To leave these tests out of a run entirely, whatever the
variable says, use `--filter "Category!=RequiresElevation"`.

A new test that needs raw capture or any other privilege must use one of the two attributes
instead of `[Fact]` / `[Theory]`.

## Root certificate of the tests

The tests do not use the fluxzy built-in root CA, whose private key is public, and it does not
need to be trusted by the machine. If it still is from an earlier setup, remove it with
`fluxzy cert uninstall <thumbprint>` (`fluxzy cert list` shows it).

On its first run, the test assembly creates a root CA unique to the machine and the user at
`%appdata%/.fluxzy-tests/rootca.pfx` (`~/.config/.fluxzy-tests/rootca.pfx` on Linux), points
`FLUXZY_ROOT_CERTIFICATE` at it for the test process and makes the HTTP clients of the tests trust it:

- Linux: it is added to the `CurrentUser\Root` store of .NET, which needs no privilege.
- Windows: it is added to `LocalMachine\Root` when the process is elevated, to `CurrentUser\Root`
  otherwise, which shows a confirmation dialog once.
- macOS: it is added to the keychain.

When `FLUXZY_ROOT_CERTIFICATE` is already set, the tests use that root CA instead of creating one.
