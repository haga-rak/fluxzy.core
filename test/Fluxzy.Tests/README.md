# TEST

> **Warning**
>  - Most tests are run against custom web servers (IIS, nginx, kestrel, har) which is not currently available in this solution.

# Test environment requirements

- Test must run on an elevated privilege (see below to run without it)
- Install a pcap engine 
- Install default certificate 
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

## Trusting the fluxzy root certificate

This is the one step that needs root, once per machine. Without it, every test going through
an HTTPS target fails with `PartialChain`.

```bash
dotnet run --project src/Fluxzy -f net10.0 -- cert export /tmp/fluxzy-ca.pem

# Fedora / RHEL
sudo cp /tmp/fluxzy-ca.pem /etc/pki/ca-trust/source/anchors/fluxzy-ca.crt && sudo update-ca-trust

# Debian / Ubuntu
sudo cp /tmp/fluxzy-ca.pem /usr/local/share/ca-certificates/fluxzy-ca.crt && sudo update-ca-certificates
```
