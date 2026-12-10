{
  pkgs ? import <nixpkgs> { config.allowUnfree = true; },
}:
let
  cudaMatchingWslDriver = pkgs.cudaPackages_13_3;
  linkableOutputs =
    package: map (output: package.${output}) (builtins.filter (output: output != "static") package.outputs);
  cudaToolkit = pkgs.symlinkJoin {
    name = "veloce-nnue-cuda";
    paths = pkgs.lib.concatMap linkableOutputs [
      cudaMatchingWslDriver.cuda_cudart
      cudaMatchingWslDriver.cuda_nvrtc
      cudaMatchingWslDriver.libcublas
    ];
    postBuild = "ln -s lib $out/lib64";
  };
in
pkgs.mkShell {
  packages = [
    pkgs.cargo
    pkgs.rustc
    pkgs.zstd
  ];
  CUDA_PATH = cudaToolkit;
  LD_LIBRARY_PATH = "/usr/lib/wsl/lib";
}
