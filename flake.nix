{
    description = "SchizoLC mod development environment";
    inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

    outputs = { nixpkgs, ... }: {
        devShells.x86_64-linux.default = with nixpkgs.legacyPackages.x86_64-linux;
            mkShell {
            packages = [ dotnet-sdk_10 ];
        };
    };
}
