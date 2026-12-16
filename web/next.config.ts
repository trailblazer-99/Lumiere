import type { NextConfig } from 'next';

const nextConfig: NextConfig = {
  images: {
    unoptimized: true,
  },
  transpilePackages: ['@fluentui/react-components', '@fluentui/react-icons'],
};

export default nextConfig;
