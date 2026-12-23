import { Box } from "@mui/joy";
import { type SyntheticEvent, useRef, useState } from "react";
import { useWindowFocus } from "../../../hooks/useWindowFocus";

interface BlogPostImageProps {
    src: string;
    alt: string;
}

const ANIMATED_IMAGE_PATTERN = /\.(gif|webp|apng)$/i;
const MAX_STILL_WIDTH = 960;

const coverSx = {
    position: "absolute",
    inset: 0,
    width: "100%",
    height: "100%",
    objectFit: "cover",
} as const;

function isAnimatedImageUrl(url: string): boolean {
    return ANIMATED_IMAGE_PATTERN.test(new URL(url, window.location.href).pathname);
}

function drawStillFrame(canvas: HTMLCanvasElement, image: HTMLImageElement): void {
    const scale = Math.min(1, MAX_STILL_WIDTH / image.naturalWidth);
    canvas.width = Math.round(image.naturalWidth * scale);
    canvas.height = Math.round(image.naturalHeight * scale);
    canvas.getContext("2d")?.drawImage(image, 0, 0, canvas.width, canvas.height);
}

function AnimatedBlogPostImage(props: BlogPostImageProps) {
    const { src, alt } = props;
    const canvasRef = useRef<HTMLCanvasElement>(null);
    const [hasStillFrame, setHasStillFrame] = useState(false);
    const isWindowFocused = useWindowFocus();
    const isFrozen = hasStillFrame && !isWindowFocused;

    const captureStillFrame = (event: SyntheticEvent<HTMLImageElement>) => {
        if (!canvasRef.current) {
            return;
        }
        drawStillFrame(canvasRef.current, event.currentTarget);
        setHasStillFrame(true);
    };

    return (
        <>
            <Box
                component="canvas"
                ref={canvasRef}
                role="img"
                aria-label={alt}
                sx={{ ...coverSx, display: isFrozen ? "block" : "none" }}
            />
            <Box
                component="img"
                src={src}
                alt={alt}
                loading="lazy"
                onLoad={captureStillFrame}
                sx={{ ...coverSx, display: isFrozen ? "none" : "block" }}
            />
        </>
    );
}

export default function BlogPostImage(props: BlogPostImageProps) {
    const { src, alt } = props;

    return (
        <Box sx={{ position: "relative", width: "100%", height: "100%", bgcolor: "background.level2" }}>
            {isAnimatedImageUrl(src) ? (
                <AnimatedBlogPostImage key={src} {...props} />
            ) : (
                <Box component="img" src={src} alt={alt} loading="lazy" sx={coverSx} />
            )}
        </Box>
    );
}
