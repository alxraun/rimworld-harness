// parents: @.frostline/graph/m-game-installation.xml, @.frostline/graph/ss-mod-sources.xml, @.frostline/graph/m-workshop-source.xml, @.frostline/graph/m-github-source.xml, @.frostline/graph/m-steamcmd.xml
namespace Rwh.E2ETests;

public static class NetworkTests
{

    // scenario: github
    // summary: real GitHub Releases: selection, digest, packageId, update-mods
    // requires: cli network
    // timeout: 600
    // verifies: ss-mod-sources.verify-sources, m-github-source.selection, m-github-source.digest, m-github-source.archives, s-mod-manager.verify-update
    public static Task Github() => External.Run("github");

    // scenario: workshop
    // summary: real Steam Workshop item through SteamCMD
    // requires: cli network
    // timeout: 900
    // verifies: ss-mod-sources.verify-sources, m-workshop-source.item, m-workshop-source.installation
    public static Task Workshop() => External.Run("workshop");

    // scenario: steam
    // summary: SteamCMD lookup, auth refusal, optional game depot download and refresh
    // requires: cli network
    // timeout: 1800
    // verifies: m-game-installation.copy, m-steamcmd.executable, m-steamcmd.session, m-steamcmd.verify-secret
    public static Task Steam() => External.Run("steam");
}
