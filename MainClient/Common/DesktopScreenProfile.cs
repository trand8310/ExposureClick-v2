using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MainClient.Common
{
    public struct DesktopScreenProfile
    {
        public int Width { get; }
        public int Height { get; }
        public double DevicePixelRatio { get; }

        public DesktopScreenProfile(
            int width,
            int height,
            double devicePixelRatio)
        {
            Width = width;
            Height = height;
            DevicePixelRatio = devicePixelRatio;
        }

        public string Resolution
        {
            get { return Width + "*" + Height; }
        }

        public override string ToString()
        {
            return string.Format(
                "{0}x{1}, DPR={2}",
                Width,
                Height,
                DevicePixelRatio);
        }
    }
}
