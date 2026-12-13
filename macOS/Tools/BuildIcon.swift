// Draw a sprout above a pair of server bays. Keep the source editable and offline.
import CoreGraphics
import Foundation
import ImageIO

let directory = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
let rgb = CGColorSpaceCreateDeviceRGB()
let green = CGColor(red: 0.08, green: 0.52, blue: 0.39, alpha: 1)
let deep = CGColor(red: 0.02, green: 0.21, blue: 0.25, alpha: 1)
let lime = CGColor(red: 0.82, green: 0.97, blue: 0.52, alpha: 1)
let cream = CGColor(red: 1, green: 0.97, blue: 0.84, alpha: 1)
let gradient = CGGradient(colorsSpace: rgb, colors: [green, deep] as CFArray, locations: nil)!

func icon(pixels: Int) -> CGImage {
    let cg = CGContext(data: nil, width: pixels, height: pixels, bitsPerComponent: 8,
                       bytesPerRow: 0, space: rgb, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    let scale = CGFloat(pixels) / 1024
    cg.scaleBy(x: scale, y: scale)
    func box(_ rect: CGRect, _ radius: CGFloat) {
        cg.addPath(CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil))
    }
    box(CGRect(x: 100, y: 100, width: 824, height: 824), 188)
    cg.clip()
    cg.drawLinearGradient(gradient, start: CGPoint(x: 512, y: 924), end: CGPoint(x: 512, y: 100), options: [])
    cg.setFillColor(lime)
    cg.move(to: CGPoint(x: 516, y: 574))
    cg.addQuadCurve(to: CGPoint(x: 717, y: 793), control: CGPoint(x: 510, y: 777))
    cg.addQuadCurve(to: CGPoint(x: 516, y: 574), control: CGPoint(x: 723, y: 589))
    cg.move(to: CGPoint(x: 515, y: 564))
    cg.addQuadCurve(to: CGPoint(x: 308, y: 732), control: CGPoint(x: 322, y: 542))
    cg.addQuadCurve(to: CGPoint(x: 515, y: 564), control: CGPoint(x: 480, y: 745))
    cg.fillPath()
    cg.fill(CGRect(x: 491, y: 503, width: 43, height: 99))
    for y: CGFloat in [238, 398] {
        cg.setFillColor(cream)
        box(CGRect(x: 245, y: y, width: 534, height: 124), 43)
        cg.fillPath()
        cg.setFillColor(deep)
        cg.fillEllipse(in: CGRect(x: 309, y: y + 33, width: 58, height: 58))
        box(CGRect(x: 502, y: y + 41, width: 202, height: 42), 21)
        cg.fillPath()
    }
    return cg.makeImage()!
}

for size in [16, 32, 128, 256, 512] {
    for scale in 1...2 {
        let suffix = scale == 2 ? "@2x" : ""
        let url = directory.appendingPathComponent("icon_\(size)x\(size)\(suffix).png")
        let file = CGImageDestinationCreateWithURL(url as CFURL, "public.png" as CFString, 1, nil)!
        CGImageDestinationAddImage(file, icon(pixels: size * scale), nil)
        guard CGImageDestinationFinalize(file) else { fatalError("Could not write \(url.path)") }
    }
}
