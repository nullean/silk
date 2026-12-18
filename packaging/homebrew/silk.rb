# TEMPLATE: build/bump-tap.sh fills in the __...__ placeholders from a published release's SHA256SUMS and writes the
# result to nullean/homebrew-tap as Formula/silk.rb.
class Silk < Formula
  desc "Evaluate MCP servers and agent skills against real agent CLIs"
  homepage "https://github.com/nullean/silk"
  version "__VERSION__"
  license "MIT"

  on_macos do
    # Developer ID signed and notarized. There is no Intel build.
    depends_on arch: :arm64
    url "https://github.com/nullean/silk/releases/download/__VERSION__/silk-__VERSION__-osx-arm64.zip"
    sha256 "__SHA256_OSX_ARM64__"
  end

  on_linux do
    on_arm do
      url "https://github.com/nullean/silk/releases/download/__VERSION__/silk-__VERSION__-linux-arm64.tar.gz"
      sha256 "__SHA256_LINUX_ARM64__"
    end
    on_intel do
      url "https://github.com/nullean/silk/releases/download/__VERSION__/silk-__VERSION__-linux-x64.tar.gz"
      sha256 "__SHA256_LINUX_X64__"
    end
  end

  livecheck do
    url :stable
    strategy :github_latest
  end

  def install
    bin.install "silk"
  end

  test do
    system bin/"silk", "version"
  end
end
