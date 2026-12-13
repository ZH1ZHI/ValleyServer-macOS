import SwiftUI

// A quiet, scalable landscape for the empty and running states.
struct Landscape: View {
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        Canvas { context, size in
            let night = scheme == .dark
            let w = size.width, h = size.height
            let sky = Color(hex: night ? 0x244345 : 0xD9EDE6)
            context.fill(Path(CGRect(origin: .zero, size: size)), with: .linearGradient(
                Gradient(colors: [sky, Color(hex: night ? 0x536B60 : 0xFFF0CE)]),
                startPoint: .zero, endPoint: CGPoint(x: w, y: h)))
            // Work in a right-aligned 360 × 132 area. Leave the title clear on narrow windows.
            let scale = min(h / 132, w / 570)
            context.translateBy(x: w - 360 * scale, y: h - 132 * scale)
            context.scaleBy(x: scale, y: scale)
            func shape(_ points: [(CGFloat, CGFloat)], _ color: Int) {
                var path = Path()
                for (i, p) in points.enumerated() {
                    let point = CGPoint(x: p.0, y: p.1)
                    if i == 0 { path.move(to: point) } else { path.addLine(to: point) }
                }
                path.closeSubpath()
                context.fill(path, with: .color(Color(hex: color)))
            }
            func rect(_ x: CGFloat, _ y: CGFloat, _ width: CGFloat, _ height: CGFloat, _ color: Int) {
                context.fill(Path(CGRect(x: x, y: y, width: width, height: height)), with: .color(Color(hex: color)))
            }
            context.fill(Path(ellipseIn: CGRect(x: 242, y: 19, width: 44, height: 44)),
                         with: .color(Color(hex: night ? 0xFFF0CA : 0xF6BD63)))
            for (x,y) in [(153,30),(293,49),(109,55)] {
                let color = night ? 0x64817C : 0xF8F9E9
                rect(CGFloat(x), CGFloat(y), 39, 4, color)
                rect(CGFloat(x+10), CGFloat(y-4), 16, 5, color)
            }
            shape([(19,127),(100,79),(122,87),(205,45),(220,58),(237,50),(269,71),(318,42),(360,58),(360,132),(19,132)],
                  night ? 0x395955 : 0xA8CABC)
            shape([(0,132),(118,98),(154,82),(191,92),(240,77),(300,86),(360,59),(360,132)],
                  night ? 0x28504A : 0x70A593)
            shape([(0,132),(116,105),(176,109),(251,90),(306,91),(360,84),(360,132)],
                  night ? 0x496547 : 0xB7C979)
            shape([(20,132),(170,122),(360,93),(360,132)], night ? 0x364F36 : 0x91B069)
            for (x,y,height) in [(140,108,30),(158,110,42),(323,101,51),(343,96,64),(302,101,37),(102,117,20)] {
                let a = CGFloat(x), b = CGFloat(y), d = CGFloat(height)
                rect(a-1, b-9, 3, 9, 0x685035)
                for i in 0...2 {
                    let bottom = b-5-CGFloat(i)*d*0.19
                    let radius = d * (0.26 - CGFloat(i) * 0.045)
                    shape([(a-radius,bottom),(a,bottom-d*0.58),(a+radius,bottom)], night ? 0x193D39 : 0x286954)
                }
            }
            rect(206, 78, 72, 29, night ? 0xA56841 : 0xDD8B54)
            rect(258, 57, 7, 20, 0x814733)
            shape([(198,82),(224,58),(263,58),(284,82)], 0x954836)
            shape([(204,82),(224,63),(244,82),(244,107),(204,107)], night ? 0xD9A267 : 0xFFF0BC)
            rect(217, 90, 13, 17, 0x714735)
            rect(221, 76, 6, 6, 0x714735)
            for x in [251,266] { rect(CGFloat(x),89,7,8,0xFFEBA5) }
            shape([(217,107),(230,107),(211,120),(239,132),(210,132),(191,120)], night ? 0x96805E : 0xE8CB8C)
            for x in stride(from: 264, to: 360, by: 13) {
                rect(CGFloat(x), 111, 3, 13, 0xFADEAD)
                rect(CGFloat(x), 115, 14, 2, 0xFADEAD)
            }
        }
        .accessibilityHidden(true)
    }
}

extension Color {
    init(hex: Int) {
        self.init(red: Double(hex >> 16 & 255) / 255, green: Double(hex >> 8 & 255) / 255,
                  blue: Double(hex & 255) / 255)
    }
}
