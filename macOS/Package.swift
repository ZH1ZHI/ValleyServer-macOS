// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "ValleyManager",
    platforms: [.macOS(.v13)],
    products: [.executable(name: "ValleyManager", targets: ["ValleyManager"])],
    targets: [
        .executableTarget(name: "ValleyManager"),
        .testTarget(name: "ValleyManagerTests", dependencies: ["ValleyManager"])
    ]
)
