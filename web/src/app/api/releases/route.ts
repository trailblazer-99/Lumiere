import { NextResponse } from 'next/server';
import { getReleaseFeed } from '@/lib/releases';

export const revalidate = 300;

export async function GET() {
  const feed = await getReleaseFeed();
  return NextResponse.json(feed);
}
